using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ArchiSteamFarm.Core;
using ArchiSteamFarm.Helpers.Json;
using ArchiSteamFarm.Steam;

namespace ASFSamPlugin.Scheduling;

/// <summary>
///     Runs schedules in the background. Like SAM, the wait only counts while a schedule is active and its bot is
///     online, so ASF restarts and disconnects pause the clock instead of firing a burst of catch-up unlocks. It also
///     stops while a schedule that plays its game is on hold (<see cref="GamePlayer.Holds" />).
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

	internal const string NoSchedule = "There's no schedule for this game.";
	internal const string UnlockingNow = "The schedule is unlocking an achievement right now, try again in a moment.";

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
		IReadOnlyList<string> candidates = PluginFiles.FolderCandidates(pluginDirectory, PluginFiles.SchedulesFolder);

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
			return schedule.IsQueued ? QueueOf(schedule.BotName).IndexOf(schedule) + 1 : 0;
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
				foreach (AchievementSchedule schedule in QueueOf(botName)) {
					Run(schedule, true);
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
			if (!TryFind(botName, appID, active, out AchievementSchedule? schedule, out string? failure)) {
				return failure;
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
			if (!TryFind(botName, appID, false, out AchievementSchedule? schedule, out string? failure)) {
				return failure;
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

			List<AchievementSchedule> queue = QueueOf(schedule.BotName);
			int index = queue.IndexOf(schedule);
			AchievementSchedule? before = index > 0 ? queue[index - 1] : BotSchedules(schedule.BotName).FirstOrDefault(static other => other.IsInLane);

			return before == null ? null : string.IsNullOrEmpty(before.GameName) ? "App " + before.AppID : before.GameName;
		}
	}

	/// <summary>
	///     Sets one entry's wait, or puts it back to automatic (seconds null); without an id, every remaining entry goes back
	///     to automatic. Only while the schedule isn't running, and never for an entry that's already unlocked.
	/// </summary>
	internal static string? SetWait(string botName, uint appID, string? id, long? seconds) {
		lock (Sync) {
			if (!TryFind(botName, appID, true, out AchievementSchedule? schedule, out string? failure)) {
				return failure;
			}

			if (schedule.Active) {
				return "Pause the schedule before editing its waits.";
			}

			// Paused while an unlock was on its way to Steam
			if (Busy.Contains(Key(botName, appID))) {
				return UnlockingNow;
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
			if (!TryFind(botName, appID, true, out AchievementSchedule? schedule, out string? failure)) {
				return failure;
			}

			if (schedule.IsRunning) {
				return null;
			}

			bool wasQueued = schedule.IsQueued;
			Run(schedule, true);
			Save(schedule);

			if (wasQueued) {
				Renumber(QueueOf(schedule.BotName));
			}

			return null;
		}
	}

	/// <summary>Runs this schedule now in the queue's lane; the schedule running there goes back to the front of the queue, where it left off. Schedules running alongside carry on.</summary>
	internal static string? RunNow(string botName, uint appID) {
		lock (Sync) {
			if (!TryFind(botName, appID, true, out AchievementSchedule? schedule, out string? failure)) {
				return failure;
			}

			if (schedule.IsRunning) {
				return null;
			}

			// This one isn't running, so it's never the one in the lane
			List<AchievementSchedule> queue = BotSchedules(schedule.BotName).Where(static other => other.IsInLane).OrderBy(static other => other.AppID).ToList();
			queue.AddRange(QueueOf(schedule.BotName).Where(other => !ReferenceEquals(other, schedule)));

			foreach (AchievementSchedule other in queue) {
				other.Active = false;
			}

			Renumber(queue);

			Run(schedule, false);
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
			if (!TryFind(botName, appID, false, out AchievementSchedule? schedule, out string? failure)) {
				return failure;
			}

			List<AchievementSchedule> queue = QueueOf(schedule.BotName);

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

	// The bot's queued schedules, first to last
	private static List<AchievementSchedule> QueueOf(string botName) => BotSchedules(botName).Where(static schedule => schedule.IsQueued).OrderBy(static schedule => schedule.QueueOrder).ThenBy(static schedule => schedule.AppID).ToList();

	// The schedule of a bot's game, or why the request can't go ahead. unfinished: a complete one won't do either.
	private static bool TryFind(string botName, uint appID, bool unfinished, [NotNullWhen(true)] out AchievementSchedule? schedule, [NotNullWhen(false)] out string? failure) {
		failure = !Schedules.TryGetValue(Key(botName, appID), out schedule) ? NoSchedule : unfinished && schedule.IsComplete ? "The schedule is already complete." : null;

		return failure == null;
	}

	// The lane's running schedule, then its queue, then schedules running alongside, paused, complete
	private static int Rank(AchievementSchedule schedule) => schedule.IsInLane ? 0 : schedule.IsQueued ? 1 : schedule.IsRunning ? 2 : schedule.IsComplete ? 4 : 3;

	private static void Run(AchievementSchedule schedule, bool alongside) {
		schedule.Active = true;
		schedule.Alongside = alongside;
		schedule.QueueOrder = 0;
		schedule.LastError = null;
	}

	private static string ModeOf(string botName) => Modes.TryGetValue(botName, out string? mode) ? mode : ModeQueue;

	// Runs it alongside if asked to (alongside null follows the bot's mode; ask without an answer queues). Otherwise it
	// runs in the queue's lane, or joins the end of the queue if another schedule of the bot is in the lane.
	private static void StartOrQueue(AchievementSchedule schedule, bool? alongside) {
		bool runAlongside = alongside ?? (ModeOf(schedule.BotName) == ModeParallel);

		if (runAlongside || !BotSchedules(schedule.BotName).Any(other => !ReferenceEquals(other, schedule) && other.IsInLane)) {
			Run(schedule, runAlongside);

			return;
		}

		schedule.LastError = null;
		schedule.Alongside = false;

		if (!schedule.IsQueued) {
			List<AchievementSchedule> queue = QueueOf(schedule.BotName);
			schedule.Active = false;
			schedule.QueueOrder = queue.Count > 0 ? queue[^1].QueueOrder + 1 : 1;
		}
	}

	// The lane's running schedule completed or was deleted: start the first in the queue, if nothing else is in the lane
	private static void Advance(string botName) {
		if (BotSchedules(botName).Any(static schedule => schedule.IsInLane)) {
			return;
		}

		AchievementSchedule? next = QueueOf(botName).FirstOrDefault();

		if (next == null) {
			return;
		}

		Run(next, false);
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

	// Like SAM: an error pauses the schedule, so it isn't retried blindly. Callers hold Sync.
	private static void Stop(AchievementSchedule schedule, string error) {
		schedule.Active = false;
		schedule.LastError = error;
		Save(schedule);
	}

	// False once it was deleted or replaced, which can happen while an unlock is on its way to Steam: saving it then would
	// bring it back. Callers hold Sync.
	private static bool IsCurrent(AchievementSchedule schedule) => Schedules.TryGetValue(Key(schedule.BotName, schedule.AppID), out AchievementSchedule? current) && ReferenceEquals(current, schedule);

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
				if (!schedule.IsRunning || Busy.Contains(Key(schedule.BotName, schedule.AppID))) {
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
				if (!schedule.IsRunning) {
					return;
				}

				entry = schedule.Items[schedule.Position];
			}

			Dictionary<string, bool> change = new(StringComparer.OrdinalIgnoreCase) { [entry.Id] = true };

			// Apply re-reads the current state first: an achievement that is already unlocked is just skipped
			WriteResult result = await handler.Apply(schedule.AppID, change, null, cancellationToken: CancellationToken.None).ConfigureAwait(false);

			lock (Sync) {
				if (!IsCurrent(schedule)) {
					return;
				}

				if (!result.Success) {
					Stop(schedule, $"{entry.Name}: {result.Message}");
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
				if (IsCurrent(schedule)) {
					Stop(schedule, e.Message);
				}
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

		try {
			PluginFiles.Write(path, text);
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
