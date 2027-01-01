using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ArchiSteamFarm.Core;
using SteamKit2;
using SteamKit2.Internal;

namespace ASFSamPlugin;

/// <summary>Current achievement state of one game for the bot's account. CanUnlock is false when Steam won't unlock it for the bot (archived, or in DLC it doesn't own).</summary>
internal sealed record AchievementState(AchievementDefinition Definition, bool Unlocked, DateTime? UnlockedAt, bool CanUnlock = true);

/// <summary>Current value of one integer/float stat.</summary>
internal sealed record StatState(StatDefinition Definition, double Value);

internal sealed record GameStats(uint AppID, uint CrcStats, IReadOnlyDictionary<uint, uint> StatValues, IReadOnlyList<AchievementState> Achievements, IReadOnlyList<StatState> Stats, ParsedSchema Schema) {
	internal Dictionary<string, AchievementState> AchievementsByName() {
		Dictionary<string, AchievementState> byName = new(StringComparer.OrdinalIgnoreCase);

		foreach (AchievementState achievement in Achievements) {
			byName[achievement.Definition.ApiName] = achievement;
		}

		return byName;
	}

	internal Dictionary<string, StatState> StatsByName() {
		Dictionary<string, StatState> byName = new(StringComparer.OrdinalIgnoreCase);

		foreach (StatState stat in Stats) {
			byName[stat.Definition.Name] = stat;
		}

		return byName;
	}

	/// <summary>A stat's raw value on Steam: its default when Steam sent none.</summary>
	internal uint RawValue(StatDefinition definition) => StatValues.TryGetValue(definition.StatId, out uint raw) ? raw : definition.Encode(definition.DefaultValue);
}

/// <summary>How far the account is through one game's achievements, as Steam's library shows it.</summary>
internal sealed record GameProgress(uint AppID, uint Unlocked, uint Total, float Percentage);

/// <summary>Outcome of a write. Message is human readable; Success is false when nothing (or not everything) was stored.</summary>
internal sealed record WriteResult(bool Success, string Message);

/// <summary>SteamKit2 handler that reads and writes user stats over the CM connection, the same messages the Steam client sends for a running game. Its two calls to Steam, GetStats and Store, are virtual so the tests can stand in for Steam.</summary>
internal class UserStatsHandler : ClientMsgHandler {
	private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

	// Pending requests, keyed by our source job id
	private readonly ConcurrentDictionary<ulong, (ulong GameID, TaskCompletionSource<CMsgClientGetUserStatsResponse> Tcs)> PendingGets = new();
	private readonly ConcurrentDictionary<ulong, (ulong GameID, TaskCompletionSource<CMsgClientStoreUserStatsResponse> Tcs)> PendingStores = new();

	// One read-modify-write per bot at a time, so crc_stats from the read matches the write
	private readonly SemaphoreSlim WriteLock = new(1, 1);

	// Whether the bot owns an app (a DLC): null when unknown. Achievement sets tied to DLC it doesn't own can't be unlocked.
	private readonly Func<uint, bool?> OwnsApp;

	private readonly CommitHistory Commits;

	internal UserStatsHandler(Func<uint, bool?>? ownsApp = null, Func<long>? clock = null) {
		OwnsApp = ownsApp ?? (static _ => null);
		Commits = new CommitHistory(clock);
	}

	/// <summary>Whether the bot owns an app (such as a DLC); null when unknown.</summary>
	internal bool? Owns(uint appID) => OwnsApp(appID);

	public override void HandleMsg(IPacketMsg packetMsg) {
		ArgumentNullException.ThrowIfNull(packetMsg);

		switch (packetMsg.MsgType) {
			case EMsg.ClientGetUserStatsResponse: {
				ClientMsgProtobuf<CMsgClientGetUserStatsResponse> response = new(packetMsg, SteamKitProtobuf.Model);
				Complete(PendingGets, packetMsg.TargetJobID, response.Body.game_id, response.Body);

				break;
			}
			case EMsg.ClientStoreUserStatsResponse: {
				ClientMsgProtobuf<CMsgClientStoreUserStatsResponse> response = new(packetMsg, SteamKitProtobuf.Model);
				Complete(PendingStores, packetMsg.TargetJobID, response.Body.game_id, response.Body);

				break;
			}
		}
	}

	// Player.GetAchievementsProgress takes a list of apps; Steam's library asks in batches this size
	private const int ProgressBatchSize = 100;

	// Batches in flight at once. Each batch is one round trip to Steam (about 250 ms whatever its size), so a few at a
	// time cut the wait several times over, while the low limit keeps the burst polite
	private const int ProgressParallelism = 4;

	/// <summary>Achievement progress for many games at once, from Steam's Player service (what the Steam library shows). No per-game stats are requested, so the bot doesn't appear to play anything. Returns null if the bot isn't connected or Steam didn't answer.</summary>
	internal async Task<Dictionary<uint, GameProgress>?> GetAchievementsProgress(IReadOnlyCollection<uint> appIDs, SteamTimings? timings = null) {
		ArgumentNullException.ThrowIfNull(appIDs);

		if ((Client == null) || !Client.IsConnected || (Client.SteamID == null)) {
			return null;
		}

		SteamUnifiedMessages? unified = Client.GetHandler<SteamUnifiedMessages>();

		if (unified == null) {
			return null;
		}

		Player player = unified.CreateService<Player>();
		ulong steamID = Client.SteamID.ConvertToUInt64();
		uint[][] batches = appIDs.Chunk(ProgressBatchSize).ToArray();
		Stopwatch allTime = Stopwatch.StartNew();

		List<GameProgress>?[] results = await LimitedParallel.RunAsync(batches, ProgressParallelism, batch => GetProgressBatch(unified, player, steamID, batch, timings)).ConfigureAwait(false);

		// A batch that failed in the burst (Steam can throttle) gets one more try on its own
		for (int i = 0; i < batches.Length; i++) {
			results[i] ??= await GetProgressBatch(unified, player, steamID, batches[i], timings).ConfigureAwait(false);
		}

		timings?.Add("progress", allTime.Elapsed, $"{batches.Length.ToString(CultureInfo.InvariantCulture)} batches, up to {ProgressParallelism.ToString(CultureInfo.InvariantCulture)} at a time");

		Dictionary<uint, GameProgress> result = new(appIDs.Count);

		foreach (List<GameProgress>? batch in results) {
			// As before: if any batch is missing, show no percentages rather than a partial list
			if (batch == null) {
				return null;
			}

			foreach (GameProgress progress in batch) {
				result[progress.AppID] = progress;
			}
		}

		return result;
	}

	/// <summary>One Player.GetAchievementsProgress call. Null when Steam didn't answer or refused.</summary>
	private static async Task<List<GameProgress>?> GetProgressBatch(SteamUnifiedMessages unified, Player player, ulong steamID, uint[] batch, SteamTimings? timings) {
		CPlayer_GetAchievementsProgress_Request request = new() { steamid = steamID, language = "english" };
		request.appids.AddRange(batch);

		SteamUnifiedMessages.ServiceMethodResponse<CPlayer_GetAchievementsProgress_Response> response;
		Stopwatch batchTime = Stopwatch.StartNew();

		try {
			// Through SendMessage: ASF's trimmed build drops the generated Player.GetAchievementsProgress, but keeps this and
			// the response dispatch of the Player service created above, which has to stay registered
			response = await unified.SendMessage<CPlayer_GetAchievementsProgress_Request, CPlayer_GetAchievementsProgress_Response>("Player.GetAchievementsProgress#1", request, player.Model).ToLongRunningTask().ConfigureAwait(false);
		} catch (Exception e) {
			ASF.ArchiLogger.LogGenericWarningException(e);

			return null;
		} finally {
			timings?.Add("batch", batchTime.Elapsed, $"{batch.Length.ToString(CultureInfo.InvariantCulture)} apps");
		}

		if (response.Result != EResult.OK) {
			ASF.ArchiLogger.LogGenericWarning($"SamPlugin: achievement progress for {batch.Length.ToString(CultureInfo.InvariantCulture)} apps: Steam returned {response.Result}");

			return null;
		}

		List<GameProgress> progress = new(response.Body.achievement_progress.Count);

		foreach (CPlayer_GetAchievementsProgress_Response.AchievementProgress entry in response.Body.achievement_progress) {
			progress.Add(new GameProgress(entry.appid, entry.unlocked, entry.total, entry.percentage));
		}

		return progress;
	}

	// Why Steam wouldn't give an app's stats, in words, with its result code for reference. The games list includes
	// free licences, tools and other apps without achievements or stats, so "no stats" is the common case.
	private static string StatsRefusal(EResult result) {
		string reason = result switch {
			EResult.Fail or EResult.InvalidParam or EResult.FileNotFound or EResult.NoMatch => "Steam returned no stats for this app (it may have no achievements or stats)",
			EResult.AccessDenied => "Steam refused: this account may not own the game",
			EResult.Timeout or EResult.Busy or EResult.ServiceUnavailable or EResult.TryAnotherCM => "Steam didn't answer in time, try again",
			_ => "Steam couldn't read this app's stats"
		};

		return $"{reason} ({result})";
	}

	/// <summary>Reads stats and schema for appID. steamIDForUser = 0 reads the bot's own account; any other value reads that player (needs a public profile).</summary>
	internal virtual async Task<(GameStats? Stats, string? Error)> GetStats(uint appID, CancellationToken cancellationToken = default, ulong steamIDForUser = 0, SteamTimings? timings = null) {
		ArgumentOutOfRangeException.ThrowIfZero(appID);

		if ((Client == null) || !Client.IsConnected || (Client.SteamID == null)) {
			return (null, "bot is not connected");
		}

		ClientMsgProtobuf<CMsgClientGetUserStats> request = new(EMsg.ClientGetUserStats, SteamKitProtobuf.Model) {
			SourceJobID = Client.GetNextJobID(),
			Body = {
				game_id = appID,
				steam_id_for_user = steamIDForUser != 0 ? steamIDForUser : Client.SteamID.ConvertToUInt64(),

				// We have no cached schema, so ask for any version newer than nothing; Steam then includes the schema bytes
				schema_local_version = -1,
				crc_stats = 0
			}
		};

		Stopwatch stepTime = Stopwatch.StartNew();
		CMsgClientGetUserStatsResponse? response = await SendAndWait(PendingGets, request, request.SourceJobID, appID, cancellationToken).ConfigureAwait(false);
		timings?.Add("stats", stepTime.Elapsed, response?.schema is { Length: > 0 } ? $"schema {(response.schema.Length / 1024.0).ToString("0.0", CultureInfo.InvariantCulture)} KB" : null);

		if (response == null) {
			ASF.ArchiLogger.LogGenericWarning($"SamPlugin: no ClientGetUserStatsResponse for app {appID} within {RequestTimeout.TotalSeconds}s");

			return (null, "timed out waiting for Steam's stats response");
		}

		ASF.ArchiLogger.LogGenericDebug($"SamPlugin: app {appID} stats response: eresult={(EResult) response.eresult}, schema={response.schema?.Length ?? 0} bytes, stats={response.stats.Count}, achievementBlocks={response.achievement_blocks.Count}, crc={response.crc_stats}");

		if ((EResult) response.eresult != EResult.OK) {
			return (null, StatsRefusal((EResult) response.eresult));
		}

		if ((response.schema == null) || (response.schema.Length == 0)) {
			return (null, "Steam has no achievements or stats for this app");
		}

		// A new stopwatch rather than Restart(): the trimmed ASF build doesn't include Restart
		stepTime = Stopwatch.StartNew();
		ParsedSchema? schema = StatsSchema.Parse(response.schema, appID);

		if (schema == null) {
			ASF.ArchiLogger.LogGenericWarning($"SamPlugin: could not parse {response.schema.Length}-byte schema for app {appID}");

			return (null, "could not parse the stats schema");
		}

		Dictionary<uint, uint> statValues = response.stats.GroupBy(static stat => stat.stat_id).ToDictionary(static group => group.Key, static group => group.Last().stat_value);
		Dictionary<uint, List<uint>> unlockTimes = response.achievement_blocks.GroupBy(static block => block.achievement_id).ToDictionary(static group => group.Key, static group => group.Last().unlock_time);

		// Asked once per DLC, not once per achievement: each answer goes through all the bot's licences
		Dictionary<uint, bool?> owned = new();
		bool? ownsOnce(uint dlcAppID) => owned.TryGetValue(dlcAppID, out bool? known) ? known : owned[dlcAppID] = OwnsApp(dlcAppID);

		List<AchievementState> achievements = new(schema.Achievements.Count);

		foreach (AchievementDefinition definition in schema.Achievements) {
			uint mask = 1U << definition.Bit;
			uint unlockTime = unlockTimes.TryGetValue(definition.StatId, out List<uint>? times) && (definition.Bit < times.Count) ? times[definition.Bit] : 0;

			// The bit in the block's stat value is the source of truth: Steam keeps the old unlock_time after an
			// achievement is locked again, so unlock_time is only used when the block has no stat value at all
			bool unlocked = statValues.TryGetValue(definition.StatId, out uint value) ? (value & mask) != 0 : unlockTime != 0;
			DateTime? unlockedAt = unlocked && (unlockTime != 0) ? DateTimeOffset.FromUnixTimeSeconds(unlockTime).UtcDateTime : null;

			achievements.Add(new AchievementState(definition, unlocked, unlockedAt, schema.CanUnlock(definition, ownsOnce)));
		}

		List<StatState> stats = new(schema.Stats.Count);

		foreach (StatDefinition definition in schema.Stats) {
			stats.Add(new StatState(definition, statValues.TryGetValue(definition.StatId, out uint raw) ? definition.Decode(raw) : definition.DefaultValue));
		}

		timings?.Add("parse", stepTime.Elapsed, $"{achievements.Count.ToString(CultureInfo.InvariantCulture)} achievements, {stats.Count.ToString(CultureInfo.InvariantCulture)} stats");

		return (new GameStats(appID, response.crc_stats, statValues, achievements, stats, schema), null);
	}

	/// <summary>Sets (unlock = true) or clears (unlock = false) the achievements matched by the selector. Protected ones are skipped.</summary>
	internal async Task<string> SetAchievements(uint appID, Func<AchievementState, bool> selector, bool unlock, CancellationToken cancellationToken = default) {
		ArgumentOutOfRangeException.ThrowIfZero(appID);
		ArgumentNullException.ThrowIfNull(selector);

		WriteResult result = await ReadThenWrite(
			appID, async stats => {
				Dictionary<string, bool> changes = new(StringComparer.OrdinalIgnoreCase);
				int unavailable = 0;

				foreach (AchievementState achievement in stats.Achievements.Where(selector)) {
					// Left out rather than reported one by one: Steam would refuse the whole store for any of them
					if (unlock && !achievement.Unlocked && !achievement.CanUnlock) {
						unavailable++;

						continue;
					}

					changes[achievement.Definition.ApiName] = unlock;
				}

				WriteResult written = changes.Count > 0 ? (await ApplyLocked(stats, changes, null, cancellationToken).ConfigureAwait(false)).Result : new WriteResult(true, "No matching achievements.");

				return unavailable > 0 ? written with { Message = $"{written.Message} Left {unavailable.ToString(CultureInfo.InvariantCulture)} locked: DLC not owned, or archived." } : written;
			}, cancellationToken
		).ConfigureAwait(false);

		return result.Message;
	}

	/// <summary>Applies achievement (apiName -> unlocked) and stat (name -> value) changes in one ClientStoreUserStats2 call. canRevert: remember what was stored, so Revert can put it back for five minutes.</summary>
	internal Task<WriteResult> Apply(uint appID, IReadOnlyDictionary<string, bool>? achievementChanges, IReadOnlyDictionary<string, double>? statChanges, bool canRevert = false, CancellationToken cancellationToken = default) {
		ArgumentOutOfRangeException.ThrowIfZero(appID);

		return ReadThenWrite(
			appID, async stats => {
				(WriteResult result, List<CommittedChange> stored) = await ApplyLocked(stats, achievementChanges, statChanges, cancellationToken).ConfigureAwait(false);

				if (canRevert && (stored.Count > 0)) {
					Commits.Remember(appID, stored);
				}

				return result;
			}, cancellationToken
		);
	}

	/// <summary>The game's latest commit and what reverting it would do now; null when nothing of it can be reverted, or its five minutes are over.</summary>
	internal RevertOffer? GetRevertOffer(GameStats stats) {
		ArgumentNullException.ThrowIfNull(stats);

		Commit? commit = Commits.Find(stats.AppID);

		if (commit == null) {
			return null;
		}

		List<RevertStep> steps = CommitHistory.Plan(commit, stats);

		return steps.Any(static step => step.State == RevertState.Reverts) ? new RevertOffer(commit, steps, Commits.TimeLeft(commit)) : null;
	}

	/// <summary>Puts back what a commit changed, in one store call. Anything that no longer has the committed value, or that Steam won't take back, is left alone.</summary>
	internal async Task<WriteResult> Revert(uint appID, string? commitID, CancellationToken cancellationToken = default) {
		ArgumentOutOfRangeException.ThrowIfZero(appID);

		// The time counts from the press, not from when Steam has answered the read below
		Commit? commit = Commits.Find(appID);

		if (commit == null) {
			return new WriteResult(false, "There's nothing to revert: a commit can be reverted for 5 minutes.");
		}

		if (commit.Id != commitID) {
			return new WriteResult(false, NewerCommit);
		}

		return await ReadThenWrite(
			appID, async stats => {
				// Another commit, a reset or another Revert may have finished while this one waited its turn. Only the time
				// may have run out since, so this compares with the latest commit whatever its age
				if (!Commits.IsLatest(appID, commit)) {
					return new WriteResult(false, NewerCommit);
				}

				Dictionary<string, bool> achievements = new(StringComparer.OrdinalIgnoreCase);
				Dictionary<string, double> statistics = new(StringComparer.OrdinalIgnoreCase);
				List<RevertStep> steps = CommitHistory.Plan(commit, stats);

				foreach (RevertStep step in steps.Where(static step => step.State == RevertState.Reverts)) {
					if (step.Change.IsAchievement) {
						achievements[step.Change.Id] = step.Change.Before != 0;
					} else {
						statistics[step.Change.Id] = step.To;
					}
				}

				int reverting = achievements.Count + statistics.Count;

				if (reverting == 0) {
					return new WriteResult(false, "Nothing was reverted: everything has changed since, or Steam won't take it back.");
				}

				(WriteResult result, List<CommittedChange> stored) = await ApplyLocked(stats, achievements, statistics, cancellationToken).ConfigureAwait(false);

				// Steam refused: the commit is kept, so Revert can be tried again until its time runs out
				if (stored.Count == 0) {
					return result;
				}

				Commits.Forget(appID);
				int left = steps.Count - reverting;

				return new WriteResult(true, $"Reverted {reverting.ToString(CultureInfo.InvariantCulture)} change{(reverting == 1 ? "" : "s")}.{(left > 0 ? $" Left {left.ToString(CultureInfo.InvariantCulture)} as {(left == 1 ? "it is" : "they are")}." : "")}");
			}, cancellationToken
		).ConfigureAwait(false);
	}

	private const string NewerCommit = "This game has changed since. Refresh to see what can be reverted.";

	/// <summary>Like SAM's reset: every non-protected stat goes back to its default and, optionally, every non-protected achievement is locked. Sent with explicit_reset.</summary>
	internal Task<WriteResult> Reset(uint appID, bool includeAchievements, CancellationToken cancellationToken = default) {
		ArgumentOutOfRangeException.ThrowIfZero(appID);

		return ReadThenWrite(appID, stats => ResetLocked(stats, includeAchievements, cancellationToken), cancellationToken);
	}

	// Reads the game's current state and hands it to write, with nothing else of this bot written in between
	private async Task<WriteResult> ReadThenWrite(uint appID, Func<GameStats, Task<WriteResult>> write, CancellationToken cancellationToken) {
		await WriteLock.WaitAsync(cancellationToken).ConfigureAwait(false);

		try {
			(GameStats? stats, string? error) = await GetStats(appID, cancellationToken).ConfigureAwait(false);

			return stats != null ? await write(stats).ConfigureAwait(false) : new WriteResult(false, $"Failed to read stats: {error}");
		} finally {
			WriteLock.Release();
		}
	}

	// An achievement's bit set or cleared in its stat block, on top of any other change to that block in values
	private static void SetBit(GameStats stats, Dictionary<uint, uint> values, AchievementDefinition definition, bool unlock) {
		uint mask = 1U << definition.Bit;
		uint value = BlockValue(stats, values, definition.StatId);
		values[definition.StatId] = unlock ? value | mask : value & ~mask;
	}

	private static uint BlockValue(GameStats stats, Dictionary<uint, uint> values, uint statID) => values.TryGetValue(statID, out uint changed) ? changed : stats.StatValues.TryGetValue(statID, out uint current) ? current : 0;

	private async Task<WriteResult> ResetLocked(GameStats stats, bool includeAchievements, CancellationToken cancellationToken) {
		// Send every known stat block: defaults for unprotected ones, current values for protected ones, so the reset can't touch protected data
		Dictionary<uint, uint> values = new();
		int statsReset = 0;
		int achievementsLocked = 0;

		foreach (StatDefinition definition in stats.Stats.Select(static stat => stat.Definition)) {
			uint current = stats.RawValue(definition);
			uint reset = definition.IsProtected ? current : definition.Encode(definition.DefaultValue);

			if (reset != current) {
				statsReset++;
			}

			values[definition.StatId] = reset;
		}

		foreach (AchievementState achievement in stats.Achievements) {
			if (includeAchievements && !achievement.Definition.IsProtected && achievement.Unlocked) {
				SetBit(stats, values, achievement.Definition, false);
				achievementsLocked++;
			} else {
				values[achievement.Definition.StatId] = BlockValue(stats, values, achievement.Definition.StatId);
			}
		}

		WriteResult stored = await Store(stats, values, true, cancellationToken).ConfigureAwait(false);

		if (stored.Success) {
			Commits.Forget(stats.AppID);
		}

		return stored.Success ? new WriteResult(true, $"Reset {statsReset} stat(s){(includeAchievements ? $" and locked {achievementsLocked} achievement(s)" : "")}.") : stored;
	}

	// Stored: what Steam accepted, with the values before and after; empty when nothing was stored
	private async Task<(WriteResult Result, List<CommittedChange> Stored)> ApplyLocked(GameStats stats, IReadOnlyDictionary<string, bool>? achievementChanges, IReadOnlyDictionary<string, double>? statChanges, CancellationToken cancellationToken) {
		Dictionary<uint, uint> values = new();
		List<string> changed = new();
		List<string> problems = new();
		List<CommittedChange> stored = new();

		if (achievementChanges != null) {
			Dictionary<string, AchievementState> byName = stats.AchievementsByName();

			foreach (KeyValuePair<string, bool> change in achievementChanges) {
				if (!byName.TryGetValue(change.Key, out AchievementState? achievement)) {
					problems.Add($"unknown achievement {change.Key}");

					continue;
				}

				if (achievement.Unlocked == change.Value) {
					continue;
				}

				if (achievement.Definition.IsProtected) {
					problems.Add($"{change.Key} is protected");

					continue;
				}

				// Steam refuses the whole store if it asks for one of these, so drop it and store the rest
				if (change.Value && !achievement.CanUnlock) {
					problems.Add($"{change.Key} can't be unlocked (DLC not owned, or archived)");

					continue;
				}

				SetBit(stats, values, achievement.Definition, change.Value);
				changed.Add((change.Value ? "unlocked " : "locked ") + achievement.Definition.ApiName);
				stored.Add(new CommittedChange(achievement.Definition.ApiName, achievement.Definition.DisplayName, true, change.Value ? 0U : 1U, change.Value ? 1U : 0U));
			}
		}

		if (statChanges != null) {
			Dictionary<string, StatState> byName = stats.StatsByName();

			foreach (KeyValuePair<string, double> change in statChanges) {
				if (!byName.TryGetValue(change.Key, out StatState? stat)) {
					problems.Add($"unknown stat {change.Key}");

					continue;
				}

				string? invalid = ValidateStat(stat, change.Value);

				if (invalid != null) {
					problems.Add(invalid);

					continue;
				}

				uint raw = stat.Definition.Encode(change.Value);

				uint current = stats.RawValue(stat.Definition);

				if (raw == current) {
					continue;
				}

				values[stat.Definition.StatId] = raw;
				changed.Add($"{stat.Definition.Name}={stat.Definition.Decode(raw).ToString(CultureInfo.InvariantCulture)}");
				stored.Add(new CommittedChange(stat.Definition.Name, stat.Definition.DisplayName, false, current, raw));
			}
		}

		string problemNote = problems.Count > 0 ? $" Skipped: {string.Join("; ", problems)}." : "";

		if (values.Count == 0) {
			return (new WriteResult(problems.Count == 0, $"Nothing to change.{problemNote}"), []);
		}

		WriteResult answer = await Store(stats, values, false, cancellationToken).ConfigureAwait(false);

		if (!answer.Success) {
			return (new WriteResult(false, answer.Message + problemNote), []);
		}

		return (new WriteResult(problems.Count == 0, $"Done: {string.Join(", ", changed)}.{problemNote}"), stored);
	}

	internal static string? ValidateStat(StatState stat, double value) {
		StatDefinition definition = stat.Definition;

		if (definition.IsProtected) {
			return $"{definition.Name} is protected";
		}

		if (double.IsNaN(value) || double.IsInfinity(value)) {
			return $"{definition.Name}: not a number";
		}

		if (definition.IsInteger && !double.IsInteger(value)) {
			return $"{definition.Name} must be a whole number";
		}

		if ((value < definition.MinValue) || (value > definition.MaxValue)) {
			return $"{definition.Name} must be between {definition.MinValue.ToString(CultureInfo.InvariantCulture)} and {definition.MaxValue.ToString(CultureInfo.InvariantCulture)}";
		}

		if (definition.IncrementOnly && (value < stat.Value)) {
			return $"{definition.Name} is increment-only (current {stat.Value.ToString(CultureInfo.InvariantCulture)})";
		}

		return null;
	}

	private protected virtual async Task<WriteResult> Store(GameStats stats, Dictionary<uint, uint> values, bool explicitReset, CancellationToken cancellationToken) {
		if ((Client == null) || !Client.IsConnected || (Client.SteamID == null)) {
			return new WriteResult(false, "Bot is not connected.");
		}

		ulong botSteamID = Client.SteamID.ConvertToUInt64();

		ClientMsgProtobuf<CMsgClientStoreUserStats2> request = new(EMsg.ClientStoreUserStats2, SteamKitProtobuf.Model) {
			SourceJobID = Client.GetNextJobID(),
			Body = {
				game_id = stats.AppID,
				settor_steam_id = botSteamID,
				settee_steam_id = botSteamID,
				crc_stats = stats.CrcStats,
				explicit_reset = explicitReset
			}
		};

		foreach (KeyValuePair<uint, uint> value in values) {
			request.Body.stats.Add(new CMsgClientStoreUserStats2.Stats { stat_id = value.Key, stat_value = value.Value });
		}

		CMsgClientStoreUserStatsResponse? response = await SendAndWait(PendingStores, request, request.SourceJobID, stats.AppID, cancellationToken).ConfigureAwait(false);

		if (response == null) {
			return new WriteResult(false, "Timed out waiting for Steam to confirm the write.");
		}

		if ((EResult) response.eresult != EResult.OK) {
			return new WriteResult(false, $"Steam rejected the write: {(EResult) response.eresult}{(response.stats_out_of_date ? " (stats out of date, try again)" : "")}.");
		}

		if (response.stats_failed_validation.Count > 0) {
			List<string> ids = new();

			foreach (CMsgClientStoreUserStatsResponse.Stats_Failed_Validation failed in response.stats_failed_validation) {
				ids.Add(failed.stat_id.ToString(CultureInfo.InvariantCulture));
			}

			return new WriteResult(false, $"Steam reverted {ids.Count} stat block(s) during validation (ids: {string.Join(", ", ids)}).");
		}

		return new WriteResult(true, "OK");
	}

	internal static void Complete<T>(ConcurrentDictionary<ulong, (ulong GameID, TaskCompletionSource<T> Tcs)> pending, JobID targetJobID, ulong gameID, T body) {
		// Match by the job id Steam echoes back. One that isn't waiting any more timed out: it may hold another player's
		// stats, so it mustn't answer a newer request for the same game
		if (targetJobID != JobID.Invalid) {
			if (pending.TryRemove(targetJobID.Value, out (ulong GameID, TaskCompletionSource<T> Tcs) byJob)) {
				byJob.Tcs.TrySetResult(body);
			}

			return;
		}

		// No job id: match by game
		foreach ((ulong jobID, (ulong pendingGameID, TaskCompletionSource<T> _)) in pending) {
			if ((pendingGameID == gameID) && pending.TryRemove(jobID, out (ulong GameID, TaskCompletionSource<T> Tcs) byGame)) {
				byGame.Tcs.TrySetResult(body);

				return;
			}
		}
	}

	private async Task<T?> SendAndWait<T>(ConcurrentDictionary<ulong, (ulong GameID, TaskCompletionSource<T> Tcs)> pending, IClientMsg request, JobID jobID, ulong gameID, CancellationToken cancellationToken) where T : class {
		if (Client == null) {
			return null;
		}

		TaskCompletionSource<T> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
		pending[jobID.Value] = (gameID, tcs);

		try {
			Client.Send(request);

			return await tcs.Task.WaitAsync(RequestTimeout, cancellationToken).ConfigureAwait(false);
		} catch (TimeoutException) {
			return null;
		} finally {
			pending.TryRemove(jobID.Value, out _);
		}
	}
}
