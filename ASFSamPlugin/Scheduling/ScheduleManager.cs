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
/// </summary>
internal static class ScheduleManager {
	private static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(1);
	private static readonly long MaxTickTicks = TimeSpan.FromSeconds(5).Ticks;
	private static readonly TimeSpan CheckpointInterval = TimeSpan.FromSeconds(30);

	private static readonly object Sync = new();
	private static readonly Dictionary<string, AchievementSchedule> Schedules = new(StringComparer.OrdinalIgnoreCase);
	private static readonly HashSet<string> Busy = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>One schedule at a time; others wait in the bot's queue (the default).</summary>
	internal const string ModeQueue = "queue";

	/// <summary>Every started schedule runs at once.</summary>
	internal const string ModeParallel = "parallel";

	/// <summary>The page asks on each start whether to queue or run alongside; without an answer it queues.</summary>
	internal const string ModeAsk = "ask";

	// Not *.json, so the schedule loader doesn't take it for a schedule
	private const string SettingsFileName = "bots.settings";

	private static readonly Dictionary<string, string> Modes = new(StringComparer.OrdinalIgnoreCase);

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
					foreach (BotScheduleSetting setting in settings?.Bots ?? []) {
						if (!string.IsNullOrEmpty(setting.BotName) && IsMode(setting.Mode)) {
							Modes[setting.BotName] = setting.Mode;
						}
					}
				}
			}
		} catch (Exception e) {
			ASF.ArchiLogger.LogGenericWarning($"SamPlugin: couldn't load {SettingsFileName}, every bot runs one schedule at a time: {e.Message}");
		}

		foreach (string file in System.IO.Directory.GetFiles(Directory, "*.json")) {
			try {
				AchievementSchedule? schedule = File.ReadAllText(file).ToJsonObject<AchievementSchedule>();

				if ((schedule == null) || (schedule.AppID == 0) || string.IsNullOrEmpty(schedule.BotName) || !schedule.HasValidSettings()) {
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
					schedule.Active = true;
					schedule.QueueOrder = 0;
					schedule.LastError = null;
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
			Schedules[Key(schedule.BotName, schedule.AppID)] = schedule;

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

	/// <summary>Runs this schedule now; the bot's running schedule goes back to the front of its queue, where it left off.</summary>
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
			List<AchievementSchedule> queue = mine.Where(other => !ReferenceEquals(other, schedule) && other.IsRunning).OrderBy(static other => other.AppID).ToList();
			queue.AddRange(mine.Where(other => !ReferenceEquals(other, schedule) && other.IsQueued).OrderBy(static other => other.QueueOrder).ThenBy(static other => other.AppID));

			foreach (AchievementSchedule other in queue) {
				other.Active = false;
			}

			Renumber(queue);

			schedule.Active = true;
			schedule.QueueOrder = 0;
			schedule.LastError = null;
			Save(schedule);

			return null;
		}
	}

	/// <summary>Moves a queued schedule one place earlier (up) or later in its bot's queue.</summary>
	internal static string? Move(string botName, uint appID, bool up) {
		lock (Sync) {
			if (!Schedules.TryGetValue(Key(botName, appID), out AchievementSchedule? schedule)) {
				return "There's no schedule for this game.";
			}

			if (!schedule.IsQueued) {
				return "Only a queued schedule can be moved.";
			}

			List<AchievementSchedule> queue = BotSchedules(schedule.BotName).Where(static other => other.IsQueued).OrderBy(static other => other.QueueOrder).ThenBy(static other => other.AppID).ToList();
			int index = queue.IndexOf(schedule);
			int target = up ? index - 1 : index + 1;

			if ((target < 0) || (target >= queue.Count)) {
				return null; // already first or last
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

			try {
				File.Delete(PathOf(schedule.BotName, schedule.AppID));
			} catch (Exception e) {
				ASF.ArchiLogger.LogGenericWarning($"SamPlugin: couldn't delete schedule file: {e.Message}");
			}

			// Deleting the running schedule moves the queue on, as completing it would
			if (schedule.IsRunning) {
				Advance(schedule.BotName);
			}

			return true;
		}
	}

	// ---------- queues (callers hold Sync) ----------
	private static IEnumerable<AchievementSchedule> BotSchedules(string botName) => Schedules.Values.Where(schedule => string.Equals(schedule.BotName, botName, StringComparison.OrdinalIgnoreCase));

	private static int Rank(AchievementSchedule schedule) => schedule.IsRunning ? 0 : schedule.IsQueued ? 1 : schedule.IsComplete ? 3 : 2;

	private static string ModeOf(string botName) => Modes.TryGetValue(botName, out string? mode) ? mode : ModeQueue;

	// Runs it, unless another schedule of the same bot is running and it isn't to run alongside: then it joins the end
	// of the bot's queue. alongside null follows the bot's mode (ask without an answer queues).
	private static void StartOrQueue(AchievementSchedule schedule, bool? alongside) {
		schedule.LastError = null;
		bool runAlongside = alongside ?? (ModeOf(schedule.BotName) == ModeParallel);

		if (!runAlongside && BotSchedules(schedule.BotName).Any(other => !ReferenceEquals(other, schedule) && other.IsRunning)) {
			if (!schedule.IsQueued) {
				// A plain loop: Enumerable.Max over long and DefaultIfEmpty are trimmed out of ASF's builds
				long last = 0;

				foreach (AchievementSchedule other in BotSchedules(schedule.BotName)) {
					if (other.IsQueued && (other.QueueOrder > last)) {
						last = other.QueueOrder;
					}
				}

				schedule.Active = false;
				schedule.QueueOrder = last + 1;
			}

			return;
		}

		schedule.Active = true;
		schedule.QueueOrder = 0;
	}

	// The bot's running schedule completed or was deleted: start the first in its queue, if nothing else is running
	private static void Advance(string botName) {
		List<AchievementSchedule> mine = BotSchedules(botName).ToList();

		if (mine.Any(static schedule => schedule.IsRunning)) {
			return;
		}

		AchievementSchedule? next = mine.Where(static schedule => schedule.IsQueued).OrderBy(static schedule => schedule.QueueOrder).ThenBy(static schedule => schedule.AppID).FirstOrDefault();

		if (next == null) {
			return;
		}

		next.Active = true;
		next.QueueOrder = 0;
		next.LastError = null;
		Save(next);
		ASF.ArchiLogger.LogGenericInfo($"SamPlugin: {next.BotName}'s queue started the schedule for app {next.AppID}");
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

		List<(AchievementSchedule Schedule, Bot Bot, UserStatsHandler Handler)> due = new();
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

				schedule.ElapsedTicks += delta;

				if (schedule.RemainingTicks == 0) {
					Busy.Add(Key(schedule.BotName, schedule.AppID));
					due.Add((schedule, bot, handler));
				}
			}

			if (checkpoint) {
				NextCheckpoint = DateTime.UtcNow + CheckpointInterval;

				foreach (AchievementSchedule schedule in Schedules.Values.Where(static schedule => schedule.Active)) {
					Save(schedule);
				}
			}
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

				schedule.Position++;
				schedule.ElapsedTicks = 0;
				schedule.LastError = null;

				bool completed = schedule.IsComplete;

				if (completed) {
					schedule.Active = false;
					schedule.CompletedUtc = DateTime.UtcNow;
				}

				Save(schedule);

				if (completed) {
					Advance(schedule.BotName);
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

	private static void Write(string path, string text, string what) {
		string temp = path + ".tmp";

		try {
			// File.WriteAllText is trimmed out of ASF's OS builds, so write through a FileStream
			byte[] bytes = Encoding.UTF8.GetBytes(text);

			using (FileStream stream = new(temp, FileMode.Create, FileAccess.Write, FileShare.None)) {
				stream.Write(bytes, 0, bytes.Length);
				stream.Flush(true);
			}

			File.Move(temp, path, true);
		} catch (Exception e) {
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
