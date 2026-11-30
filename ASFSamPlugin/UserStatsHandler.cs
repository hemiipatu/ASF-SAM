using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ArchiSteamFarm.Core;
using SteamKit2;
using SteamKit2.Internal;

namespace ASFSamPlugin;

/// <summary>Current achievement state of one game for the bot's account.</summary>
internal sealed record AchievementState(AchievementDefinition Definition, bool Unlocked, DateTime? UnlockedAt);

internal sealed record GameStats(uint AppID, uint CrcStats, IReadOnlyDictionary<uint, uint> StatValues, IReadOnlyList<AchievementState> Achievements);

/// <summary>SteamKit2 handler that reads and writes user stats over the CM connection, the same messages the Steam client sends for a running game.</summary>
internal sealed class UserStatsHandler : ClientMsgHandler {
	private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

	// Pending requests, keyed by our source job id
	private readonly ConcurrentDictionary<ulong, (ulong GameID, TaskCompletionSource<CMsgClientGetUserStatsResponse> Tcs)> PendingGets = new();
	private readonly ConcurrentDictionary<ulong, (ulong GameID, TaskCompletionSource<CMsgClientStoreUserStatsResponse> Tcs)> PendingStores = new();

	// One read-modify-write per bot at a time, so crc_stats from the read matches the write
	private readonly SemaphoreSlim WriteLock = new(1, 1);

	public override void HandleMsg(IPacketMsg packetMsg) {
		ArgumentNullException.ThrowIfNull(packetMsg);

		switch (packetMsg.MsgType) {
			case EMsg.ClientGetUserStatsResponse: {
				ClientMsgProtobuf<CMsgClientGetUserStatsResponse> response = new(packetMsg);
				Complete(PendingGets, packetMsg.TargetJobID, response.Body.game_id, response.Body);

				break;
			}
			case EMsg.ClientStoreUserStatsResponse: {
				ClientMsgProtobuf<CMsgClientStoreUserStatsResponse> response = new(packetMsg);
				Complete(PendingStores, packetMsg.TargetJobID, response.Body.game_id, response.Body);

				break;
			}
		}
	}

	internal async Task<(GameStats? Stats, string? Error)> GetStats(uint appID, CancellationToken cancellationToken = default) {
		ArgumentOutOfRangeException.ThrowIfZero(appID);

		if ((Client == null) || !Client.IsConnected || (Client.SteamID == null)) {
			return (null, "bot is not connected");
		}

		ClientMsgProtobuf<CMsgClientGetUserStats> request = new(EMsg.ClientGetUserStats) {
			SourceJobID = Client.GetNextJobID(),
			Body = {
				game_id = appID,
				steam_id_for_user = Client.SteamID.ConvertToUInt64(),

				// We have no cached schema, so ask for any version newer than nothing; Steam then includes the schema bytes
				schema_local_version = -1,
				crc_stats = 0
			}
		};

		CMsgClientGetUserStatsResponse? response = await SendAndWait(PendingGets, request, request.SourceJobID, appID, cancellationToken).ConfigureAwait(false);

		if (response == null) {
			ASF.ArchiLogger.LogGenericWarning($"SamPlugin: no ClientGetUserStatsResponse for app {appID} within {RequestTimeout.TotalSeconds}s");

			return (null, "timed out waiting for Steam's stats response");
		}

		ASF.ArchiLogger.LogGenericDebug($"SamPlugin: app {appID} stats response: eresult={(EResult) response.eresult}, schema={response.schema?.Length ?? 0} bytes, stats={response.stats.Count}, achievementBlocks={response.achievement_blocks.Count}, crc={response.crc_stats}");

		if ((EResult) response.eresult != EResult.OK) {
			return (null, $"Steam returned {(EResult) response.eresult} (does this account own the game, and does it have achievements?)");
		}

		if ((response.schema == null) || (response.schema.Length == 0)) {
			return (null, "Steam did not include the stats schema");
		}

		List<AchievementDefinition>? definitions = StatsSchema.ParseAchievements(response.schema, appID);

		if (definitions == null) {
			ASF.ArchiLogger.LogGenericWarning($"SamPlugin: could not parse {response.schema.Length}-byte schema for app {appID}");

			return (null, "could not parse the stats schema");
		}

		Dictionary<uint, uint> statValues = response.stats.GroupBy(static stat => stat.stat_id).ToDictionary(static group => group.Key, static group => group.Last().stat_value);
		Dictionary<uint, List<uint>> unlockTimes = response.achievement_blocks.GroupBy(static block => block.achievement_id).ToDictionary(static group => group.Key, static group => group.Last().unlock_time);

		List<AchievementState> achievements = new(definitions.Count);

		foreach (AchievementDefinition definition in definitions) {
			uint mask = 1U << definition.Bit;
			bool unlocked = statValues.TryGetValue(definition.StatId, out uint value) && ((value & mask) != 0);
			DateTime? unlockedAt = null;

			if (unlockTimes.TryGetValue(definition.StatId, out List<uint>? times) && (definition.Bit < times.Count) && (times[definition.Bit] != 0)) {
				unlocked = true;
				unlockedAt = DateTimeOffset.FromUnixTimeSeconds(times[definition.Bit]).UtcDateTime;
			}

			achievements.Add(new AchievementState(definition, unlocked, unlockedAt));
		}

		return (new GameStats(appID, response.crc_stats, statValues, achievements), null);
	}

	/// <summary>Sets (unlock = true) or clears (unlock = false) the given achievements. Protected achievements must already be filtered out by the caller.</summary>
	internal async Task<string> SetAchievements(uint appID, Func<AchievementState, bool> selector, bool unlock, CancellationToken cancellationToken = default) {
		ArgumentOutOfRangeException.ThrowIfZero(appID);
		ArgumentNullException.ThrowIfNull(selector);

		await WriteLock.WaitAsync(cancellationToken).ConfigureAwait(false);

		try {
			(GameStats? stats, string? error) = await GetStats(appID, cancellationToken).ConfigureAwait(false);

			if (stats == null) {
				return $"Failed to read stats: {error}";
			}

			List<AchievementState> selected = stats.Achievements.Where(selector).ToList();

			if (selected.Count == 0) {
				return "No matching achievements.";
			}

			List<string> skippedProtected = selected.Where(static achievement => achievement.Definition.IsProtected).Select(static achievement => achievement.Definition.ApiName).ToList();
			List<AchievementState> toChange = selected.Where(achievement => !achievement.Definition.IsProtected && (achievement.Unlocked != unlock)).ToList();

			string protectedNote = skippedProtected.Count > 0 ? $" Skipped {skippedProtected.Count} protected: {string.Join(", ", skippedProtected)}." : "";

			if (toChange.Count == 0) {
				return $"Nothing to change.{protectedNote}";
			}

			// Achievements are bits of a "bits" stat: change the bits, then send each changed block's new value
			Dictionary<uint, uint> newValues = new();

			foreach (AchievementState achievement in toChange) {
				uint statID = achievement.Definition.StatId;

				if (!newValues.TryGetValue(statID, out uint value)) {
					value = stats.StatValues.TryGetValue(statID, out uint current) ? current : 0;
				}

				uint mask = 1U << achievement.Definition.Bit;
				newValues[statID] = unlock ? value | mask : value & ~mask;
			}

			if ((Client == null) || !Client.IsConnected || (Client.SteamID == null)) {
				return "Bot is not connected.";
			}

			ulong botSteamID = Client.SteamID.ConvertToUInt64();

			ClientMsgProtobuf<CMsgClientStoreUserStats2> request = new(EMsg.ClientStoreUserStats2) {
				SourceJobID = Client.GetNextJobID(),
				Body = {
					game_id = appID,
					settor_steam_id = botSteamID,
					settee_steam_id = botSteamID,
					crc_stats = stats.CrcStats,
					explicit_reset = false
				}
			};

			foreach ((uint statID, uint value) in newValues) {
				request.Body.stats.Add(new CMsgClientStoreUserStats2.Stats { stat_id = statID, stat_value = value });
			}

			CMsgClientStoreUserStatsResponse? response = await SendAndWait(PendingStores, request, request.SourceJobID, appID, cancellationToken).ConfigureAwait(false);

			if (response == null) {
				return $"Timed out waiting for Steam to confirm the write.{protectedNote}";
			}

			if ((EResult) response.eresult != EResult.OK) {
				return $"Steam rejected the write: {(EResult) response.eresult}{(response.stats_out_of_date ? " (stats out of date, try again)" : "")}.{protectedNote}";
			}

			if (response.stats_failed_validation.Count > 0) {
				return $"Steam reverted {response.stats_failed_validation.Count} stat block(s) during validation (ids: {string.Join(", ", response.stats_failed_validation.Select(static stat => stat.stat_id))}).{protectedNote}";
			}

			string verb = unlock ? "Unlocked" : "Locked";

			return $"{verb} {toChange.Count}: {string.Join(", ", toChange.Select(static achievement => achievement.Definition.ApiName))}.{protectedNote}";
		} finally {
			WriteLock.Release();
		}
	}

	private static void Complete<T>(ConcurrentDictionary<ulong, (ulong GameID, TaskCompletionSource<T> Tcs)> pending, JobID targetJobID, ulong gameID, T body) {
		// Prefer the job id Steam echoes back; fall back to matching by game id in case it isn't set
		if ((targetJobID != JobID.Invalid) && pending.TryRemove(targetJobID.Value, out (ulong GameID, TaskCompletionSource<T> Tcs) byJob)) {
			byJob.Tcs.TrySetResult(body);

			return;
		}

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
