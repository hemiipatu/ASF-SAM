using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ArchiSteamFarm.Core;
using ArchiSteamFarm.Helpers.Json;
using ArchiSteamFarm.Steam;

namespace ASFSamPlugin.Scheduling;

/// <summary>
///     Runs schedules in the background. Like SAM, the wait only counts while a schedule is active and its bot is
///     online, so ASF restarts and disconnects pause the clock instead of firing a burst of catch-up unlocks.
///     State lives in plugins/ASFSamPlugin/schedules/&lt;bot&gt;_&lt;appid&gt;.json.
///     By default each bot runs one schedule at a time: starting another while one runs puts it in the bot's queue
///     (<see cref="AchievementSchedule.QueueOrder" />), and the queue moves on when the running schedule completes or is
///     deleted. Pausing the running schedule, or a Steam error, holds the queue. Schedules that were already running
///     side by side before queues existed keep running. A bot can instead run several at once, or have the page ask on
///     each start (<see cref="ModeQueue" />, <see cref="ModeParallel" />, <see cref="ModeAsk" />, in bots.settings).
///     Schedules run alongside (<see cref="AchievementSchedule.Alongside" />) sit outside the queue's lane: they don't
///     hold it up, and finishing them doesn't move it on.
/// </summary>
internal static class ScheduleManager {
	private static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(1);
	private static readonly long MaxTickTicks = TimeSpan.FromSeconds(5).Ticks;
	private static readonly TimeSpan CheckpointInterval = TimeSpan.FromSeconds(30);

	private static readonly object Sync = new();
	private static readonly Dictionary<string, AchievementSchedule> Schedules = new(StringComparer.OrdinalIgnoreCase);
	private static readonly HashSet<string> Busy = new(StringComparer.OrdinalIgnoreCase);

	// The text last written to each file (under Sync), so a checkpoint doesn't rewrite and flush a schedule that hasn't
	// changed, such as one whose bot is offline
	private static readonly Dictionary<string, string> Written = new(StringComparer.Ordinal);

	/// <summary>One schedule at a time; others wait in the bot's queue (the default).</summary>
	internal const string ModeQueue = "queue";

	/// <summary>Every started schedule runs at once.</summary>
	internal const string ModeParallel = "parallel";

	/// <summary>The page asks on each start whether to queue or run alongside; without an answer it queues.</summary>
	internal const string ModeAsk = "ask";

	// Not *.json, so the schedule loader doesn't take it for a schedule
	private const string SettingsFileName = "bots.settings";

	private static readonly Dictionary<string, string> Modes = new(StringComparer.OrdinalIgnoreCase);

	// Games of deleted schedules that the plugin put in ASF's farming queue and still has to take out (under Sync)
	private static readonly List<(string BotName, uint AppID)> LeftInFarmingQueue = [];

	private static string? Directory;
	private static Timer? TickTimer;
	private static long LastTick;
	private static DateTime NextCheckpoint;

	/// <summary>Where schedules are stored, or null when scheduling couldn't start.</summary>
	internal static string? StoragePath => Directory;

	internal static string? StartError { get; private set; }

	internal static void Start(string pluginDirectory) {
		// Prefer the plugin folder; fall back to %LOCALAPPDATA% when ASF can't write there (e.g. under Program Files)
		string[] candidates = [
			Path.Join(pluginDirectory, "schedules"),
			Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ASFSamPlugin", "schedules")
		];

		foreach (string candidate in candidates) {
			if (IsWritable(candidate)) {
				Directory = candidate;

				break;
			}
		}

		if (Directory == null) {
			StartError = $"No writable folder for schedules (tried {string.Join(" and ", candidates)}).";
			ASF.ArchiLogger.LogGenericWarning("SamPlugin: scheduling disabled. " + StartError);

			return;
		}

		ASF.ArchiLogger.LogGenericInfo($"SamPlugin: schedules are stored in {Directory}");

		try {
			string settingsPath = Path.Join(Directory, SettingsFileName);

			if (File.Exists(settingsPath)) {
				BotScheduleSettings? settings = File.ReadAllText(settingsPath).ToJsonObject<BotScheduleSettings>();

				lock (Sync) {
					foreach (BotScheduleSetting setting in (settings?.Bots ?? []).Where(static setting => !string.IsNullOrEmpty(setting.BotName) && IsMode(setting.Mode))) {
						Modes[setting.BotName] = setting.Mode;
					}
				}
			}
		} catch (Exception e) {
			ASF.ArchiLogger.LogGenericWarning($"SamPlugin: couldn't load {SettingsFileName}, every bot runs one schedule at a time: {e.Message}");
		}

		foreach (string file in System.IO.Directory.GetFiles(Directory, "*.json")) {
			try {
				AchievementSchedule? schedule = File.ReadAllText(file).ToJsonObject<AchievementSchedule>();

				if ((schedule == null) || (schedule.AppID == 0) || string.IsNullOrEmpty(schedule.BotName) || !schedule.HasValidSettings() || !schedule.HasValidEditedWaits()) {
					ASF.ArchiLogger.LogGenericWarning($"SamPlugin: ignoring invalid schedule file {file}");

					continue;
				}

				lock (Sync) {
					Schedules[Key(schedule.BotName, schedule.AppID)] = schedule;
				}
			} catch (Exception e) {
				ASF.ArchiLogger.LogGenericWarning($"SamPlugin: couldn't load schedule {file}: {e.Message}");
			}
		}

		LastTick = Environment.TickCount64;
		NextCheckpoint = DateTime.UtcNow + CheckpointInterval;
		TickTimer = new Timer(static _ => Tick(), null, TickInterval, TickInterval);
	}

	internal static AchievementSchedule? Get(string botName, uint appID) {
		lock (Sync) {
			return Schedules.TryGetValue(Key(botName, appID), out AchievementSchedule? schedule) ? schedule : null;
		}
	}

	/// <summary>Every schedule, by bot: the running ones first, then the queue in order, then paused, then complete.</summary>
	internal static List<AchievementSchedule> List() {
		lock (Sync) {
			List<AchievementSchedule> result = new(Schedules.Values);

			result.Sort(
				static (left, right) => {
					int order = string.Compare(left.BotName, right.BotName, StringComparison.OrdinalIgnoreCase);

					if (order == 0) {
						order = Rank(left).CompareTo(Rank(right));
					}

					if ((order == 0) && left.IsQueued) {
						order = left.QueueOrder.CompareTo(right.QueueOrder);
					}

					return order != 0 ? order : left.AppID.CompareTo(right.AppID);
				}
			);

			return result;
		}
	}

	/// <summary>1-based place in its bot's queue, or 0 when it isn't queued.</summary>
	internal static int QueuePlace(AchievementSchedule schedule) {
		lock (Sync) {
			if (!schedule.IsQueued) {
				return 0;
			}

			return 1 + BotSchedules(schedule.BotName).Count(other => other.IsQueued && ((other.QueueOrder < schedule.QueueOrder) || ((other.QueueOrder == schedule.QueueOrder) && (other.AppID < schedule.AppID))));
		}
	}

	internal static bool IsBusy(string botName, uint appID) {
		lock (Sync) {
			return Busy.Contains(Key(botName, appID));
		}
	}

	internal static bool IsMode(string? mode) => mode is ModeQueue or ModeParallel or ModeAsk;

	/// <summary>How the bot runs its schedules: <see cref="ModeQueue" /> unless set otherwise.</summary>
	internal static string GetMode(string botName) {
		lock (Sync) {
			return ModeOf(botName);
		}
	}

	/// <summary>Sets how the bot runs its schedules. Switching to several at once starts its whole queue.</summary>
	internal static string? SetMode(string botName, string mode) {
		if (!IsMode(mode)) {
			return "The mode must be queue, parallel or ask.";
		}

		if (Directory == null) {
			return "Scheduling is disabled: " + StartError;
		}

		lock (Sync) {
			if (mode == ModeQueue) {
				Modes.Remove(botName);
			} else {
				Modes[botName] = mode;
			}

			SaveSettings();

			if (mode == ModeParallel) {
				foreach (AchievementSchedule schedule in BotSchedules(botName).Where(static schedule => schedule.IsQueued).ToList()) {
					RunAlongside(schedule);
					Save(schedule);
				}
			}

			return null;
		}
	}

	/// <summary>
	///     Saves a new schedule, replacing any existing one for the same bot and game. start: run it, or queue it if the
	///     bot is busy. alongside: true runs it next to the bot's running schedule, false queues it, null follows the bot's mode.
	/// </summary>
	internal static void Add(AchievementSchedule schedule, bool start, bool? alongside = null) {
		schedule.Active = false;
		schedule.QueueOrder = 0;

		lock (Sync) {
			string key = Key(schedule.BotName, schedule.AppID);

			// The replaced schedule may have put the game in ASF's farming queue: this one takes that over
			schedule.InFarmingQueue = Schedules.TryGetValue(key, out AchievementSchedule? replaced) && replaced.InFarmingQueue;
			Schedules[key] = schedule;

			if (start && !schedule.IsComplete) {
				StartOrQueue(schedule, alongside);
			}

			Save(schedule);
		}
	}

	/// <summary>Resume (run it, or queue it if the bot is busy; see <see cref="Add" /> for alongside) or pause. Pausing a queued schedule takes it out of the queue.</summary>
	internal static string? SetActive(string botName, uint appID, bool active, bool? alongside = null) {
		lock (Sync) {
			if (!Schedules.TryGetValue(Key(botName, appID), out AchievementSchedule? schedule)) {
				return "There's no schedule for this game.";
			}

			if (active && schedule.IsComplete) {
				return "The schedule is already complete.";
			}

			if (active) {
				StartOrQueue(schedule, alongside);
			} else {
				schedule.Active = false;
				schedule.QueueOrder = 0;
			}

			Save(schedule);

			return null;
		}
	}

	/// <summary>Sets whether the game is played while the schedule runs; takes effect at once.</summary>
	internal static string? SetPlay(string botName, uint appID, bool play) {
		lock (Sync) {
			if (!Schedules.TryGetValue(Key(botName, appID), out AchievementSchedule? schedule)) {
				return "There's no schedule for this game.";
			}

			schedule.PlayWhileRunning = play;
			Save(schedule);

			return null;
		}
	}

	/// <summary>The bots <see cref="GamePlayer" /> has something to do for: a game to play, or one to take out of ASF's farming queue.</summary>
	internal static HashSet<string> BotsToPlay() {
		HashSet<string> result = new(StringComparer.OrdinalIgnoreCase);

		lock (Sync) {
			foreach (AchievementSchedule schedule in Schedules.Values.Where(static schedule => schedule.WantsToPlay || schedule.InFarmingQueue)) {
				result.Add(schedule.BotName);
			}

			foreach ((string botName, _) in LeftInFarmingQueue) {
				result.Add(botName);
			}
		}

		return result;
	}

	/// <summary>
	///     The games the bot should play now, by AppID. toRemove: games the plugin put in ASF's farming queue whose schedules no
	///     longer play them; they count as taken out from here on.
	/// </summary>
	internal static List<uint> GamesToPlay(string botName, int limit, out List<uint> toRemove) {
		List<uint> result = [];
		toRemove = [];

		lock (Sync) {
			foreach (AchievementSchedule schedule in BotSchedules(botName).OrderBy(static schedule => schedule.AppID)) {
				if (schedule.WantsToPlay && (result.Count < limit)) {
					result.Add(schedule.AppID);
				} else if (schedule.InFarmingQueue) {
					schedule.InFarmingQueue = false;
					toRemove.Add(schedule.AppID);
					Save(schedule);
				}
			}

			for (int i = LeftInFarmingQueue.Count - 1; i >= 0; i--) {
				(string leftBot, uint appID) = LeftInFarmingQueue[i];

				if (!string.Equals(leftBot, botName, StringComparison.OrdinalIgnoreCase)) {
					continue;
				}

				LeftInFarmingQueue.RemoveAt(i);

				// A new schedule for the same game took it over
				if (result.Contains(appID) && Schedules.TryGetValue(Key(botName, appID), out AchievementSchedule? schedule)) {
					schedule.InFarmingQueue = true;
					Save(schedule);
				} else if (!toRemove.Contains(appID)) {
					toRemove.Add(appID);
				}
			}
		}

		return result;
	}

	/// <summary>The plugin has put the game in ASF's farming queue.</summary>
	internal static void SetInFarmingQueue(string botName, uint appID) {
		lock (Sync) {
			if (Schedules.TryGetValue(Key(botName, appID), out AchievementSchedule? schedule)) {
				schedule.InFarmingQueue = true;
				Save(schedule);
			} else {
				LeftInFarmingQueue.Add((botName, appID)); // deleted meanwhile
			}
		}
	}

	/// <summary>The game a queued schedule waits for: the one before it in the queue or, for the first, the one in the lane; null when nothing runs there.</summary>
	internal static string? WaitsFor(AchievementSchedule schedule) {
		lock (Sync) {
			if (!schedule.IsQueued) {
				return null;
			}

			AchievementSchedule? before = null;

			foreach (AchievementSchedule other in BotSchedules(schedule.BotName).Where(other => other.IsInLane || (other.IsQueued && !ReferenceEquals(other, schedule)))) {
				if (other.IsInLane) {
					before ??= other;
				} else if (((other.QueueOrder < schedule.QueueOrder) || ((other.QueueOrder == schedule.QueueOrder) && (other.AppID < schedule.AppID))) && ((before == null) || before.IsInLane || (other.QueueOrder > before.QueueOrder))) {
					before = other;
				}
			}

			return before == null ? null : string.IsNullOrEmpty(before.GameName) ? "App " + before.AppID : before.GameName;
		}
	}

	/// <summary>
	///     Sets one entry's wait, or puts it back to automatic (seconds null); without an id, every remaining entry goes back
	///     to automatic. Only while the schedule isn't running, and never for an entry that's already unlocked.
	/// </summary>
	internal static string? SetWait(string botName, uint appID, string? id, long? seconds) {
		lock (Sync) {
			string key = Key(botName, appID);

			if (!Schedules.TryGetValue(key, out AchievementSchedule? schedule)) {
				return "There's no schedule for this game.";
			}

			if (schedule.IsComplete) {
				return "The schedule is already complete.";
			}

			if (schedule.Active) {
				return "Pause the schedule before editing its waits.";
			}

			// Paused while an unlock was on its way to Steam
			if (Busy.Contains(key)) {
				return "The schedule is unlocking an achievement right now, try again in a moment.";
			}

			if (string.IsNullOrEmpty(id)) {
				if (seconds.HasValue) {
					return "Say which achievement's wait to change.";
				}

				for (int i = schedule.Position; i < schedule.Items.Count; i++) {
					schedule.Items[i].EditedWaitTicks = null;
				}

				Save(schedule);

				return null;
			}

			int index = schedule.Items.FindIndex(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));

			if (index < 0) {
				return "That achievement isn't in this schedule.";
			}

			if (index < schedule.Position) {
				return "That achievement is already unlocked.";
			}

			if (seconds.HasValue && !AchievementSchedule.IsValidEditedWait(index, seconds.Value)) {
				return AchievementSchedule.EditedWaitLimits(index);
			}

			schedule.Items[index].EditedWaitTicks = seconds * TimeSpan.TicksPerSecond;
			Save(schedule);

			return null;
		}
	}

	/// <summary>Starts a queued or paused schedule now, next to whatever the bot is running; the rest of the queue keeps its order.</summary>
	internal static string? StartAlongside(string botName, uint appID) {
		lock (Sync) {
			if (!Schedules.TryGetValue(Key(botName, appID), out AchievementSchedule? schedule)) {
				return "There's no schedule for this game.";
			}

			if (schedule.IsComplete) {
				return "The schedule is already complete.";
			}

			if (schedule.IsRunning) {
				return null;
			}

			bool wasQueued = schedule.IsQueued;
			RunAlongside(schedule);
			Save(schedule);

			if (wasQueued) {
				Renumber(BotSchedules(schedule.BotName).Where(static other => other.IsQueued).OrderBy(static other => other.QueueOrder).ThenBy(static other => other.AppID).ToList());
			}

			return null;
		}
	}

	/// <summary>Runs this schedule now in the queue's lane; the schedule running there goes back to the front of the queue, where it left off. Schedules running alongside carry on.</summary>
	internal static string? RunNow(string botName, uint appID) {
		lock (Sync) {
			if (!Schedules.TryGetValue(Key(botName, appID), out AchievementSchedule? schedule)) {
				return "There's no schedule for this game.";
			}

			if (schedule.IsComplete) {
				return "The schedule is already complete.";
			}

			if (schedule.IsRunning) {
				return null;
			}

			List<AchievementSchedule> mine = BotSchedules(schedule.BotName).ToList();
			List<AchievementSchedule> queue = mine.Where(other => !ReferenceEquals(other, schedule) && other.IsInLane).OrderBy(static other => other.AppID).ToList();
			queue.AddRange(mine.Where(other => !ReferenceEquals(other, schedule) && other.IsQueued).OrderBy(static other => other.QueueOrder).ThenBy(static other => other.AppID));

			foreach (AchievementSchedule other in queue) {
				other.Active = false;
			}

			Renumber(queue);

			schedule.Active = true;
			schedule.Alongside = false;
			schedule.QueueOrder = 0;
			schedule.LastError = null;
			Save(schedule);

			return null;
		}
	}

	/// <summary>
	///     Moves a queued schedule one place earlier (up) or later in its bot's queue. Up from first place runs it now in the
	///     queue's lane, as <see cref="RunNow" /> does, and the schedule running there goes back to first place; down on that
	///     running schedule swaps it back the same way. ranNow: one of those happened.
	/// </summary>
	internal static string? Move(string botName, uint appID, bool up, out bool ranNow) {
		ranNow = false;

		lock (Sync) {
			if (!Schedules.TryGetValue(Key(botName, appID), out AchievementSchedule? schedule)) {
				return "There's no schedule for this game.";
			}

			List<AchievementSchedule> queue = BotSchedules(schedule.BotName).Where(static other => other.IsQueued).OrderBy(static other => other.QueueOrder).ThenBy(static other => other.AppID).ToList();

			if (!up && schedule.IsInLane) {
				if (queue.Count == 0) {
					return null; // nothing queued behind it
				}

				ranNow = true;

				return RunNow(queue[0].BotName, queue[0].AppID);
			}

			if (!schedule.IsQueued) {
				return "Only a queued schedule, or the queue's running schedule, can be moved.";
			}

			int index = queue.IndexOf(schedule);
			int target = up ? index - 1 : index + 1;

			if (target < 0) {
				ranNow = true;

				return RunNow(schedule.BotName, schedule.AppID);
			}

			if (target >= queue.Count) {
				return null; // already last
			}

			(queue[index], queue[target]) = (queue[target], queue[index]);
			Renumber(queue);

			return null;
		}
	}

	internal static bool Delete(string botName, uint appID) {
		lock (Sync) {
			string key = Key(botName, appID);

			// Build the path from the stored schedule, not from the request
			if (!Schedules.Remove(key, out AchievementSchedule? schedule)) {
				return false;
			}

			if (schedule.InFarmingQueue) {
				LeftInFarmingQueue.Add((schedule.BotName, schedule.AppID));
			}

			string path = PathOf(schedule.BotName, schedule.AppID);
			Written.Remove(path);

			try {
				File.Delete(path);
			} catch (Exception e) {
				ASF.ArchiLogger.LogGenericWarning($"SamPlugin: couldn't delete schedule file: {e.Message}");
			}

			// Deleting the lane's running schedule moves the queue on, as completing it would
			if (schedule.IsInLane) {
				Advance(schedule.BotName);
			}

			return true;
		}
	}

	// ---------- queues (callers hold Sync) ----------
	private static IEnumerable<AchievementSchedule> BotSchedules(string botName) => Schedules.Values.Where(schedule => string.Equals(schedule.BotName, botName, StringComparison.OrdinalIgnoreCase));

	// The lane's running schedule, then its queue, then schedules running alongside, paused, complete
	private static int Rank(AchievementSchedule schedule) => schedule.IsInLane ? 0 : schedule.IsQueued ? 1 : schedule.IsRunning ? 2 : schedule.IsComplete ? 4 : 3;

	private static void RunAlongside(AchievementSchedule schedule) {
		schedule.Active = true;
		schedule.Alongside = true;
		schedule.QueueOrder = 0;
		schedule.LastError = null;
	}

	private static string ModeOf(string botName) => Modes.TryGetValue(botName, out string? mode) ? mode : ModeQueue;

	// Runs it alongside if asked to (alongside null follows the bot's mode; ask without an answer queues). Otherwise it
	// runs in the queue's lane, or joins the end of the queue if another schedule of the bot is in the lane.
	private static void StartOrQueue(AchievementSchedule schedule, bool? alongside) {
		schedule.LastError = null;
		bool runAlongside = alongside ?? (ModeOf(schedule.BotName) == ModeParallel);

		if (runAlongside) {
			RunAlongside(schedule);

			return;
		}

		schedule.Alongside = false;

		if (BotSchedules(schedule.BotName).Any(other => !ReferenceEquals(other, schedule) && other.IsInLane)) {
			if (!schedule.IsQueued) {
				// A plain loop: Enumerable.Max over long and DefaultIfEmpty are trimmed out of ASF's builds
				long last = 0;

				foreach (AchievementSchedule other in BotSchedules(schedule.BotName).Where(static other => other.IsQueued)) {
					last = Math.Max(last, other.QueueOrder);
				}

				schedule.Active = false;
				schedule.QueueOrder = last + 1;
			}

			return;
		}

		schedule.Active = true;
		schedule.QueueOrder = 0;
	}

	// The lane's running schedule completed or was deleted: start the first in the queue, if nothing else is in the lane
	private static void Advance(string botName) {
		List<AchievementSchedule> mine = BotSchedules(botName).ToList();

		if (mine.Any(static schedule => schedule.IsInLane)) {
			return;
		}

		AchievementSchedule? next = mine.Where(static schedule => schedule.IsQueued).OrderBy(static schedule => schedule.QueueOrder).ThenBy(static schedule => schedule.AppID).FirstOrDefault();

		if (next == null) {
			return;
		}

		next.Active = true;
		next.Alongside = false;
		next.QueueOrder = 0;
		next.LastError = null;
		Save(next);
		ASF.ArchiLogger.LogGenericInfo($"SamPlugin: {next.BotName}'s queue started the schedule for app {next.AppID}");
	}

	// Its last achievement was unlocked: stop it, save it, and move the queue on if it ran in the lane (one running
	// alongside just finishes). Callers hold Sync.
	private static void Complete(AchievementSchedule schedule) {
		bool wasInLane = schedule.Active && !schedule.Alongside;
		schedule.Active = false;
		schedule.CompletedUtc = DateTime.UtcNow;
		Save(schedule);

		if (wasInLane) {
			Advance(schedule.BotName);
		}
	}

	// Gives the queue the places 1, 2, 3... in this order, saving the ones that changed
	private static void Renumber(List<AchievementSchedule> queue) {
		for (int i = 0; i < queue.Count; i++) {
			if (queue[i].QueueOrder != i + 1) {
				queue[i].QueueOrder = i + 1;
				Save(queue[i]);
			}
		}
	}

	private static int Ticking;

	private static void Tick() {
		// Timer callbacks can overlap if a tick is slow; skip instead of double counting time
		if (Interlocked.Exchange(ref Ticking, 1) == 1) {
			return;
		}

		try {
			TickCore();
			GamePlayer.Tick();
		} catch (Exception e) {
			ASF.ArchiLogger.LogGenericException(e);
		} finally {
			Volatile.Write(ref Ticking, 0);
		}
	}

	private static void TickCore() {
		long now = Environment.TickCount64;
		long delta = Math.Min(Math.Max(0, now - LastTick) * TimeSpan.TicksPerMillisecond, MaxTickTicks);
		LastTick = now;

		// Most ticks have nothing due: only make the list when something is
		List<(AchievementSchedule Schedule, Bot Bot, UserStatsHandler Handler)>? due = null;
		bool checkpoint = DateTime.UtcNow >= NextCheckpoint;

		lock (Sync) {
			foreach (AchievementSchedule schedule in Schedules.Values) {
				if (!schedule.Active || schedule.IsComplete || Busy.Contains(Key(schedule.BotName, schedule.AppID))) {
					continue;
				}

				// No time accrues while the bot is missing or offline
				if ((Bot.BotsReadOnly == null) || !Bot.BotsReadOnly.TryGetValue(schedule.BotName, out Bot? bot) || !bot.IsConnectedAndLoggedOn || !SamPlugin.TryGetHandler(bot, out UserStatsHandler? handler)) {
					continue;
				}

				if (schedule.WantsToPlay && GamePlayer.Holds(bot, schedule.AppID)) {
					continue;
				}

				schedule.ElapsedTicks += delta;

				if (schedule.RemainingTicks == 0) {
					Busy.Add(Key(schedule.BotName, schedule.AppID));
					(due ??= new()).Add((schedule, bot, handler));
				}
			}

			if (checkpoint) {
				NextCheckpoint = DateTime.UtcNow + CheckpointInterval;

				foreach (AchievementSchedule schedule in Schedules.Values.Where(static schedule => schedule.Active)) {
					Save(schedule);
				}
			}
		}

		if (due == null) {
			return;
		}

		foreach ((AchievementSchedule schedule, Bot bot, UserStatsHandler handler) in due) {
			_ = Task.Run(() => UnlockNext(schedule, bot, handler));
		}
	}

	private static async Task UnlockNext(AchievementSchedule schedule, Bot bot, UserStatsHandler handler) {
		string key = Key(schedule.BotName, schedule.AppID);

		try {
			ScheduledAchievement entry;

			lock (Sync) {
				if (!schedule.Active || schedule.IsComplete) {
					return;
				}

				entry = schedule.Items[schedule.Position];
			}

			Dictionary<string, bool> change = new(StringComparer.OrdinalIgnoreCase) { [entry.Id] = true };

			// Apply re-reads the current state first: an achievement that is already unlocked is just skipped
			WriteResult result = await handler.Apply(schedule.AppID, change, null, CancellationToken.None).ConfigureAwait(false);

			lock (Sync) {
				if (!Schedules.TryGetValue(key, out AchievementSchedule? current) || !ReferenceEquals(current, schedule)) {
					return; // deleted or replaced meanwhile
				}

				if (!result.Success) {
					// Like SAM: Steam errors pause the schedule so it isn't retried blindly
					schedule.Active = false;
					schedule.LastError = $"{entry.Name}: {result.Message}";
					Save(schedule);
					bot.ArchiLogger.LogGenericWarning($"SamPlugin: schedule for app {schedule.AppID} paused: {schedule.LastError}");

					return;
				}

				entry.UnlockedUtc = DateTime.UtcNow;
				schedule.Position++;
				schedule.ElapsedTicks = 0;
				schedule.LastError = null;

				if (schedule.IsComplete) {
					Complete(schedule);
				} else {
					Save(schedule);
				}
			}

			bot.ArchiLogger.LogGenericInfo($"SamPlugin: schedule for app {schedule.AppID} unlocked {entry.Id} ({schedule.Position}/{schedule.Items.Count})");
		} catch (Exception e) {
			bot.ArchiLogger.LogGenericException(e);

			lock (Sync) {
				schedule.Active = false;
				schedule.LastError = e.Message;
				Save(schedule);
			}
		} finally {
			lock (Sync) {
				Busy.Remove(key);
			}
		}
	}

	// Callers hold Sync
	private static void Save(AchievementSchedule schedule) {
		if (Directory == null) {
			return;
		}

		Write(PathOf(schedule.BotName, schedule.AppID), schedule.ToJsonText(true), "schedule");
	}

	// Callers hold Sync
	private static void SaveSettings() {
		if (Directory == null) {
			return;
		}

		BotScheduleSettings settings = new();

		foreach (KeyValuePair<string, string> entry in Modes) {
			settings.Bots.Add(new BotScheduleSetting { BotName = entry.Key, Mode = entry.Value });
		}

		Write(Path.Join(Directory, SettingsFileName), settings.ToJsonText(true), "schedule settings");
	}

	// Callers hold Sync
	private static void Write(string path, string text, string what) {
		// Already on disk exactly like this: skip the write and its flush
		if (Written.TryGetValue(path, out string? last) && string.Equals(last, text, StringComparison.Ordinal)) {
			return;
		}

		string temp = path + ".tmp";

		try {
			// File.WriteAllText is trimmed out of ASF's OS builds, so write through a FileStream
			byte[] bytes = Encoding.UTF8.GetBytes(text);

			using (FileStream stream = new(temp, FileMode.Create, FileAccess.Write, FileShare.None)) {
				stream.Write(bytes, 0, bytes.Length);
				stream.Flush(true);
			}

			File.Move(temp, path, true);
			Written[path] = text;
		} catch (Exception e) {
			// Unknown state on disk: the next save writes again
			Written.Remove(path);
			ASF.ArchiLogger.LogGenericWarning($"SamPlugin: couldn't save {what} {path}: {e.Message}");
		}
	}

	private static bool IsWritable(string directory) {
		try {
			System.IO.Directory.CreateDirectory(directory);
			string probe = Path.Join(directory, ".write-test");

			using (FileStream stream = new(probe, FileMode.Create, FileAccess.Write, FileShare.None)) {
				stream.WriteByte(0);
			}

			File.Delete(probe);

			return true;
		} catch (Exception) {
			return false;
		}
	}

	private static string Key(string botName, uint appID) => botName + "_" + appID;

	// GetFileName keeps a bot name with path separators from pointing outside the schedules folder
	private static string PathOf(string botName, uint appID) => Path.Join(Directory ?? "", Path.GetFileName(Key(botName, appID) + ".json"));
}
