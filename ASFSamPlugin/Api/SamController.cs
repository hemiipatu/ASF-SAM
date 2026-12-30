using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using ArchiSteamFarm.Core;
using ArchiSteamFarm.IPC.Controllers.Api;
using ArchiSteamFarm.IPC.Responses;
using ArchiSteamFarm.Steam;
using ASFSamPlugin.Scheduling;
using Microsoft.AspNetCore.Mvc;

namespace ASFSamPlugin.Api;

/// <summary>Backend for the SAM web page (served at /SAM). Lives under /Api so ASF's IPC password protection applies.</summary>
[Route("Api/SAM")]
public sealed class SamController : ArchiController {
	private const string CdnBase = "https://cdn.cloudflare.steamstatic.com/steamcommunity/public/images/apps/";

	private const string RanNow = "Running now. The schedule it replaced is first in the queue.";

	/// <summary>Plugin version and scheduling status, shown in the page footer.</summary>
	[HttpGet("Info")]
	[ProducesResponseType<GenericResponse<SamInfo>>((int) HttpStatusCode.OK)]
	public ActionResult<GenericResponse> InfoGet() =>
		Ok(
			new GenericResponse<SamInfo>(
				new SamInfo {
					Version = typeof(SamController).Assembly.GetName().Version?.ToString() ?? "",
					AsfUiIntegrated = AsfUiMenu.Integrated,
					SchedulingEnabled = ScheduleManager.StoragePath != null,
					SchedulesPath = ScheduleManager.StoragePath,
					SchedulingError = ScheduleManager.StoragePath == null ? ScheduleManager.StartError ?? "Scheduling hasn't started." : null
				}
			)
		);

	/// <summary>Lists ASF bots and whether they're connected.</summary>
	[HttpGet("Bots")]
	[ProducesResponseType<GenericResponse<List<SamBot>>>((int) HttpStatusCode.OK)]
	public ActionResult<GenericResponse> BotsGet() {
		List<SamBot> result = new();

		if (Bot.BotsReadOnly != null) {
			foreach (Bot bot in Bot.BotsReadOnly.Values) {
				result.Add(new SamBot { Name = bot.BotName, SteamID = bot.SteamID.ToString(CultureInfo.InvariantCulture), Connected = bot.IsConnectedAndLoggedOn, ScheduleMode = ScheduleManager.GetMode(bot.BotName) });
			}
		}

		result.Sort(static (left, right) => string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase));

		return Ok(new GenericResponse<List<SamBot>>(result));
	}

	/// <summary>Lists the games the bot owns.</summary>
	[HttpGet("{botName:required}/Games")]
	[ProducesResponseType<GenericResponse<List<SamGame>>>((int) HttpStatusCode.OK)]
	[ProducesResponseType<GenericResponse>((int) HttpStatusCode.BadRequest)]
	public async Task<ActionResult<GenericResponse>> GamesGet(string botName) {
		(Bot? bot, ActionResult<GenericResponse>? error) = FindBot(botName);

		if (bot == null) {
			return error!;
		}

		SteamTimings timings = new();
		Stopwatch ownedTime = Stopwatch.StartNew();
		Dictionary<uint, string>? owned = await bot.ArchiHandler.GetOwnedGames(bot.SteamID).ConfigureAwait(false);
		timings.Add("owned", ownedTime.Elapsed, owned != null ? $"{owned.Count.ToString(CultureInfo.InvariantCulture)} games" : "no answer");

		if (owned == null) {
			ReportTimings(timings, $"{bot.BotName} games list");

			return StatusCode((int) HttpStatusCode.ServiceUnavailable, new GenericResponse(false, "Steam didn't return the owned games list, try again."));
		}

		// Achievement progress is optional: if Steam doesn't answer, the list still loads, just without percentages
		Dictionary<uint, GameProgress>? progress = SamPlugin.TryGetHandler(bot, out UserStatsHandler? handler)
			? await handler.GetAchievementsProgress(owned.Keys, timings).ConfigureAwait(false)
			: null;

		List<SamGame> result = new(owned.Count);

		foreach (KeyValuePair<uint, string> game in owned) {
			GameProgress? known = null;
			progress?.TryGetValue(game.Key, out known);

			result.Add(
				new SamGame {
					AppID = game.Key,
					Name = game.Value,
					Unlocked = known?.Unlocked,
					Total = known?.Total,
					Percentage = known is { Total: > 0 } ? known.Percentage : null
				}
			);
		}

		result.Sort(static (left, right) => string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase));
		ReportTimings(timings, $"{bot.BotName} games list{(progress == null ? " (no progress)" : "")}");

		return Ok(new GenericResponse<List<SamGame>>(result));
	}

	/// <summary>Achievements and stats of one game for the bot's account.</summary>
	[HttpGet("{botName:required}/Games/{appID:required}")]
	[ProducesResponseType<GenericResponse<SamGameDetails>>((int) HttpStatusCode.OK)]
	[ProducesResponseType<GenericResponse>((int) HttpStatusCode.BadRequest)]
	public async Task<ActionResult<GenericResponse>> GameGet(string botName, uint appID) {
		(UserStatsHandler? handler, ActionResult<GenericResponse>? error) = FindHandler(botName, appID);

		if (handler == null) {
			return error!;
		}

		SteamTimings timings = new();
		(GameStats? stats, string? failure) = await handler.GetStats(appID, HttpContext.RequestAborted, timings: timings).ConfigureAwait(false);
		ReportTimings(timings, $"app {appID.ToString(CultureInfo.InvariantCulture)}{(stats == null ? " (failed)" : "")}");

		if (stats == null) {
			return BadRequest(new GenericResponse(false, $"Failed to read stats for {appID}: {failure}"));
		}

		SamGameDetails details = new() { AppID = appID };
		string iconBase = CdnBase + appID + "/";

		foreach (AchievementState achievement in stats.Achievements) {
			AchievementDefinition definition = achievement.Definition;

			details.Achievements.Add(
				new SamAchievement {
					ApiName = definition.ApiName,
					Name = definition.DisplayName,
					Description = definition.Description,
					IconUrl = definition.Icon.Length > 0 ? iconBase + definition.Icon : null,
					IconGrayUrl = definition.IconGray.Length > 0 ? iconBase + definition.IconGray : null,
					Hidden = definition.Hidden,
					Protected = definition.IsProtected,
					SetID = stats.Schema.SetOf(definition)?.Id ?? AchievementSet.BaseGameId,
					CanUnlock = achievement.CanUnlock,
					Unlocked = achievement.Unlocked,
					UnlockTime = achievement.UnlockedAt.HasValue ? new DateTimeOffset(achievement.UnlockedAt.Value, TimeSpan.Zero).ToUnixTimeSeconds() : null
				}
			);
		}

		foreach (AchievementSet set in stats.Schema.Sets) {
			details.Sets.Add(
				new SamAchievementSet {
					ID = set.Id,
					Name = set.Name,
					DlcAppID = set.DlcAppId,
					Archived = set.Archived,
					Owned = set.IsDlc ? handler.Owns(set.DlcAppId) : null
				}
			);
		}

		foreach (StatState stat in stats.Stats) {
			StatDefinition definition = stat.Definition;

			details.Stats.Add(
				new SamStat {
					ID = definition.StatId,
					Name = definition.Name,
					DisplayName = definition.DisplayName,
					Type = definition.Kind == StatKind.Integer ? "int" : definition.Kind == StatKind.Float ? "float" : "avgrate",
					Value = Finite(stat.Value),
					Min = Finite(definition.MinValue),
					Max = Finite(definition.MaxValue),
					IncrementOnly = definition.IncrementOnly,
					Protected = definition.IsProtected
				}
			);
		}

		details.Revert = SamRevert.From(handler.GetRevertOffer(stats));

		return Ok(new GenericResponse<SamGameDetails>(details));
	}

	/// <summary>Applies achievement and stat changes in one store call.</summary>
	[HttpPost("{botName:required}/Games/{appID:required}")]
	[ProducesResponseType<GenericResponse>((int) HttpStatusCode.OK)]
	[ProducesResponseType<GenericResponse>((int) HttpStatusCode.BadRequest)]
	public async Task<ActionResult<GenericResponse>> GamePost(string botName, uint appID, [FromBody] SamChangesRequest request) {
		ArgumentNullException.ThrowIfNull(request);

		(UserStatsHandler? handler, ActionResult<GenericResponse>? error) = FindHandler(botName, appID);

		if (handler == null) {
			return error!;
		}

		WriteResult result = await handler.Apply(appID, request.Achievements, request.Stats, true, CancellationToken.None).ConfigureAwait(false);

		return Ok(new GenericResponse(result.Success, result.Message));
	}

	/// <summary>Puts back what the game's latest commit changed, for five minutes after it.</summary>
	[HttpPost("{botName:required}/Games/{appID:required}/Revert")]
	[ProducesResponseType<GenericResponse>((int) HttpStatusCode.OK)]
	[ProducesResponseType<GenericResponse>((int) HttpStatusCode.BadRequest)]
	public async Task<ActionResult<GenericResponse>> RevertPost(string botName, uint appID, [FromBody] SamRevertRequest request) {
		ArgumentNullException.ThrowIfNull(request);

		(UserStatsHandler? handler, ActionResult<GenericResponse>? error) = FindHandler(botName, appID);

		if (handler == null) {
			return error!;
		}

		WriteResult result = await handler.Revert(appID, request.Id, CancellationToken.None).ConfigureAwait(false);

		return Ok(new GenericResponse(result.Success, result.Message));
	}

	/// <summary>Resets the game's stats to defaults (and optionally locks achievements). Protected entries are kept.</summary>
	[HttpPost("{botName:required}/Games/{appID:required}/Reset")]
	[ProducesResponseType<GenericResponse>((int) HttpStatusCode.OK)]
	[ProducesResponseType<GenericResponse>((int) HttpStatusCode.BadRequest)]
	public async Task<ActionResult<GenericResponse>> ResetPost(string botName, uint appID, [FromBody] SamResetRequest request) {
		ArgumentNullException.ThrowIfNull(request);

		(UserStatsHandler? handler, ActionResult<GenericResponse>? error) = FindHandler(botName, appID);

		if (handler == null) {
			return error!;
		}

		WriteResult result = await handler.Reset(appID, request.IncludeAchievements, CancellationToken.None).ConfigureAwait(false);

		return Ok(new GenericResponse(result.Success, result.Message));
	}

	/// <summary>All schedules (any bot).</summary>
	[HttpGet("Schedules")]
	[ProducesResponseType<GenericResponse<List<SamScheduleView>>>((int) HttpStatusCode.OK)]
	public ActionResult<GenericResponse> SchedulesGet([FromQuery] string? bot = null) {
		List<SamScheduleView> result = new();

		// bot: only that bot's schedules, so a long list isn't sent for one bot
		foreach (AchievementSchedule schedule in ScheduleManager.List().Where(schedule => string.IsNullOrEmpty(bot) || string.Equals(schedule.BotName, bot, StringComparison.OrdinalIgnoreCase))) {
			result.Add(SamScheduleView.From(schedule, false));
		}

		return Ok(new GenericResponse<List<SamScheduleView>>(result));
	}

	/// <summary>The schedule for one bot + game (Result is null when there is none).</summary>
	[HttpGet("{botName:required}/Games/{appID:required}/Schedule")]
	[ProducesResponseType<GenericResponse<SamScheduleView>>((int) HttpStatusCode.OK)]
	public ActionResult<GenericResponse> ScheduleGet(string botName, uint appID) {
		AchievementSchedule? schedule = ScheduleManager.Get(botName, appID);

		return Ok(new GenericResponse<SamScheduleView>(true, schedule != null ? SamScheduleView.From(schedule, true) : null));
	}

	/// <summary>Resolves the source player and builds a schedule without saving it.</summary>
	[HttpPost("{botName:required}/Games/{appID:required}/Schedule/Preview")]
	[ProducesResponseType<GenericResponse<SamScheduleView>>((int) HttpStatusCode.OK)]
	[ProducesResponseType<GenericResponse>((int) HttpStatusCode.BadRequest)]
	public async Task<ActionResult<GenericResponse>> SchedulePreviewPost(string botName, uint appID, [FromBody] SamScheduleRequest request) {
		ArgumentNullException.ThrowIfNull(request);

		(AchievementSchedule? schedule, string? failure) = await BuildSchedule(botName, appID, request).ConfigureAwait(false);

		return schedule == null ? BadRequest(new GenericResponse(false, failure)) : Ok(new GenericResponse<SamScheduleView>(SamScheduleView.From(schedule, true)));
	}

	/// <summary>Builds, saves and (optionally) starts a schedule, replacing any existing one for this bot + game.</summary>
	[HttpPost("{botName:required}/Games/{appID:required}/Schedule")]
	[ProducesResponseType<GenericResponse<SamScheduleView>>((int) HttpStatusCode.OK)]
	[ProducesResponseType<GenericResponse>((int) HttpStatusCode.BadRequest)]
	public async Task<ActionResult<GenericResponse>> SchedulePost(string botName, uint appID, [FromBody] SamScheduleRequest request) {
		ArgumentNullException.ThrowIfNull(request);

		if (ScheduleManager.StoragePath == null) {
			return BadRequest(new GenericResponse(false, "Scheduling is disabled: " + ScheduleManager.StartError));
		}

		if (ScheduleManager.IsBusy(botName, appID)) {
			return BadRequest(new GenericResponse(false, ScheduleManager.UnlockingNow));
		}

		(AchievementSchedule? schedule, string? failure) = await BuildSchedule(botName, appID, request).ConfigureAwait(false);

		if (schedule == null) {
			return BadRequest(new GenericResponse(false, failure));
		}

		if (schedule.Items.Count == 0) {
			return BadRequest(new GenericResponse(false, "Nothing to schedule: the player has no eligible achievements you're missing."));
		}

		ScheduleManager.Add(schedule, request.Start, request.Alongside);

		return Ok(new GenericResponse<SamScheduleView>(SamScheduleView.From(schedule, true)));
	}

	[HttpPost("{botName:required}/Games/{appID:required}/Schedule/Pause")]
	[ProducesResponseType<GenericResponse>((int) HttpStatusCode.OK)]
	public ActionResult<GenericResponse> SchedulePausePost(string botName, uint appID) {
		string? failure = ScheduleManager.SetActive(botName, appID, false);

		return Outcome(failure, "Paused.");
	}

	/// <summary>Sets one achievement's wait in a schedule that isn't running, or puts one or all of them back to automatic.</summary>
	[HttpPost("{botName:required}/Games/{appID:required}/Schedule/Wait")]
	[ProducesResponseType<GenericResponse<SamScheduleView>>((int) HttpStatusCode.OK)]
	[ProducesResponseType<GenericResponse>((int) HttpStatusCode.BadRequest)]
	public ActionResult<GenericResponse> ScheduleWaitPost(string botName, uint appID, [FromBody] SamScheduleWaitRequest request) {
		ArgumentNullException.ThrowIfNull(request);

		string? failure = ScheduleManager.SetWait(botName, appID, request.Id, request.Seconds);

		return ScheduleAnswer(botName, appID, failure);
	}

	/// <summary>Sets whether the game is played, its cards first, while the schedule runs.</summary>
	[HttpPost("{botName:required}/Games/{appID:required}/Schedule/Play")]
	[ProducesResponseType<GenericResponse<SamScheduleView>>((int) HttpStatusCode.OK)]
	[ProducesResponseType<GenericResponse>((int) HttpStatusCode.BadRequest)]
	public ActionResult<GenericResponse> SchedulePlayPost(string botName, uint appID, [FromBody] SamSchedulePlayRequest request) {
		ArgumentNullException.ThrowIfNull(request);

		string? failure = ScheduleManager.SetPlay(botName, appID, request.Play);

		return ScheduleAnswer(botName, appID, failure);
	}

	/// <summary>Runs the schedule, or queues it when the bot is already running another.</summary>
	[HttpPost("{botName:required}/Games/{appID:required}/Schedule/Resume")]
	[ProducesResponseType<GenericResponse>((int) HttpStatusCode.OK)]
	public ActionResult<GenericResponse> ScheduleResumePost(string botName, uint appID, [FromQuery] bool? alongside = null) {
		string? failure = ScheduleManager.SetActive(botName, appID, true, alongside);

		return Outcome(failure, StartedMessage(botName, appID));
	}

	/// <summary>Runs the schedule now; the bot's running schedule goes back to the front of its queue.</summary>
	[HttpPost("{botName:required}/Games/{appID:required}/Schedule/RunNow")]
	[ProducesResponseType<GenericResponse>((int) HttpStatusCode.OK)]
	public ActionResult<GenericResponse> ScheduleRunNowPost(string botName, uint appID) {
		string? failure = ScheduleManager.RunNow(botName, appID);

		return Outcome(failure, RanNow);
	}

	/// <summary>Starts a queued or paused schedule now, alongside whatever the bot is running; the rest of the queue keeps its order.</summary>
	[HttpPost("{botName:required}/Games/{appID:required}/Schedule/RunAlongside")]
	[ProducesResponseType<GenericResponse>((int) HttpStatusCode.OK)]
	public ActionResult<GenericResponse> ScheduleRunAlongsidePost(string botName, uint appID) {
		string? failure = ScheduleManager.StartAlongside(botName, appID);

		return Outcome(failure, "Running alongside the queue.");
	}

	/// <summary>Moves a queued schedule one place earlier in its bot's queue; from first place it runs now, and the bot's running schedule goes back to the front of its queue.</summary>
	[HttpPost("{botName:required}/Games/{appID:required}/Schedule/MoveUp")]
	[ProducesResponseType<GenericResponse>((int) HttpStatusCode.OK)]
	public ActionResult<GenericResponse> ScheduleMoveUpPost(string botName, uint appID) {
		string? failure = ScheduleManager.Move(botName, appID, true, out bool ranNow);

		return Outcome(failure, ranNow ? RanNow : "Moved up.");
	}

	/// <summary>Moves a queued schedule one place later in its bot's queue; on the bot's running schedule, the first queued one runs in its place and this one goes back to the front of the queue.</summary>
	[HttpPost("{botName:required}/Games/{appID:required}/Schedule/MoveDown")]
	[ProducesResponseType<GenericResponse>((int) HttpStatusCode.OK)]
	public ActionResult<GenericResponse> ScheduleMoveDownPost(string botName, uint appID) {
		string? failure = ScheduleManager.Move(botName, appID, false, out bool ranNow);

		return Outcome(failure, ranNow ? "Moved down. The first queued schedule is running now, and this one is first in the queue." : "Moved down.");
	}

	/// <summary>Sets how the bot runs its schedules: queue (one at a time), parallel (several at once; starts its queue) or ask.</summary>
	[HttpPost("{botName:required}/ScheduleMode")]
	[ProducesResponseType<GenericResponse>((int) HttpStatusCode.OK)]
	[ProducesResponseType<GenericResponse>((int) HttpStatusCode.BadRequest)]
	public ActionResult<GenericResponse> ScheduleModePost(string botName, [FromBody] SamScheduleModeRequest request) {
		ArgumentNullException.ThrowIfNull(request);

		if ((Bot.BotsReadOnly == null) || !Bot.BotsReadOnly.ContainsKey(botName)) {
			return BadRequest(new GenericResponse(false, $"There's no bot named {botName}."));
		}

		string? failure = ScheduleManager.SetMode(botName, request.Mode);

		if (failure != null) {
			return BadRequest(new GenericResponse(false, failure));
		}

		return Ok(new GenericResponse(true, request.Mode switch {
			ScheduleManager.ModeParallel => $"{botName} now runs its schedules at once; any queued ones have started.",
			ScheduleManager.ModeAsk => $"{botName} now asks on each start whether to queue or run alongside.",
			_ => $"{botName} now runs one schedule at a time; schedules started from now on are queued."
		}));
	}

	// The outcome of a schedule's button: failure says why nothing changed, or is null
	private ActionResult<GenericResponse> Outcome(string? failure, string success) => Ok(new GenericResponse(failure == null, failure ?? success));

	// The changed schedule, or why it wasn't changed
	private ActionResult<GenericResponse> ScheduleAnswer(string botName, uint appID, string? failure) {
		AchievementSchedule? schedule = ScheduleManager.Get(botName, appID);

		return (failure != null) || (schedule == null)
			? BadRequest(new GenericResponse(false, failure ?? ScheduleManager.NoSchedule))
			: Ok(new GenericResponse<SamScheduleView>(SamScheduleView.From(schedule, true)));
	}

	private static string StartedMessage(string botName, uint appID) {
		AchievementSchedule? schedule = ScheduleManager.Get(botName, appID);
		int place = schedule != null ? ScheduleManager.QueuePlace(schedule) : 0;

		return place > 0 ? $"Queued: {botName} is running another schedule, this one is number {place.ToString(CultureInfo.InvariantCulture)} in its queue." : "Running.";
	}

	[HttpDelete("{botName:required}/Games/{appID:required}/Schedule")]
	[ProducesResponseType<GenericResponse>((int) HttpStatusCode.OK)]
	public ActionResult<GenericResponse> ScheduleDelete(string botName, uint appID) {
		bool deleted = ScheduleManager.Delete(botName, appID);

		return Ok(new GenericResponse(deleted, deleted ? "Schedule deleted. Unlocked achievements stay unlocked." : ScheduleManager.NoSchedule));
	}

	private async Task<(AchievementSchedule? Schedule, string? Error)> BuildSchedule(string botName, uint appID, SamScheduleRequest request) {
		(UserStatsHandler? handler, ActionResult<GenericResponse>? error) = FindHandler(botName, appID);

		if (handler == null) {
			return (null, (error?.Result as ObjectResult)?.Value is GenericResponse response ? response.Message : "Bot unavailable.");
		}

		if ((request.Speed < 1) || (request.Speed > AchievementSchedule.MaxSpeedFactor) || double.IsNaN(request.Speed)) {
			return (null, "Speed must be between 1 and 1000.");
		}

		if (request.BreakEnabled && ((request.BreakThresholdHours <= 0) || (request.BreakThresholdHours > 8760) || (request.BreakMinutes < 0) || (request.BreakMinutes > 10080) || (request.BreakMinutes > request.BreakThresholdHours * 60))) {
			return (null, "Break settings are out of range (threshold 0.1-8760 hours, break 0-10080 minutes and not longer than the threshold).");
		}

		CancellationToken cancellationToken = HttpContext.RequestAborted;
		(SourcePlayer? source, string? failure) = await ScheduleBuilder.ResolveProfile(request.ProfileUrl, cancellationToken).ConfigureAwait(false);

		if (source == null) {
			return (null, failure);
		}

		Bot? bot = Bot.BotsReadOnly?.GetValueOrDefault(botName);

		if ((bot != null) && (source.SteamID == bot.SteamID)) {
			return (null, "Choose another player's profile.");
		}

		(GameStats? own, string? ownFailure) = await handler.GetStats(appID, cancellationToken).ConfigureAwait(false);

		if (own == null) {
			return (null, $"Failed to read the bot's stats: {ownFailure}");
		}

		(Dictionary<string, uint>? unlocks, string? sourceFailure) = await ScheduleBuilder.GetSourceUnlocks(handler, appID, source.SteamID, cancellationToken).ConfigureAwait(false);

		if (unlocks == null) {
			return (null, sourceFailure);
		}

		AchievementSchedule schedule = ScheduleBuilder.Build(own, unlocks, source, bot?.BotName ?? botName, request.GameName ?? "");
		schedule.PlayWhileRunning = request.Play;
		schedule.SpeedFactor = request.Speed;
		schedule.BreakThresholdTicks = request.BreakEnabled ? TimeSpan.FromHours(request.BreakThresholdHours).Ticks : 0;
		schedule.BreakTicks = request.BreakEnabled ? TimeSpan.FromMinutes(request.BreakMinutes).Ticks : 0;

		if (request.Waits is { Count: > 0 }) {
			Dictionary<string, long> waits = new(StringComparer.OrdinalIgnoreCase);

			foreach (SamScheduleWaitRequest wait in request.Waits.Where(static wait => !string.IsNullOrEmpty(wait?.Id) && wait.Seconds.HasValue)) {
				waits[wait.Id!] = wait.Seconds!.Value;
			}

			string? waitFailure = schedule.ApplyEditedWaits(waits);

			if (waitFailure != null) {
				return (null, waitFailure);
			}
		}

		return (schedule, null);
	}

	// Measuring load speed (see SteamTimings): the numbers in the browser's developer tools, and a line in ASF's log
	// at Debug level (written only while ASF's Debug setting is on), so normal logs aren't filled by every load and prefetch
	private void ReportTimings(SteamTimings timings, string what) {
		HttpContext.Response.Headers["Server-Timing"] = timings.ToServerTiming();
		ASF.ArchiLogger.LogGenericDebug($"SamPlugin: timing {what}: {timings.ToLogLine()}");
	}

	internal static double? Finite(double value) => double.IsNaN(value) || double.IsInfinity(value) ? null : value;

	private (Bot? Bot, ActionResult<GenericResponse>? Error) FindBot(string botName) {
		if (string.IsNullOrEmpty(botName) || (Bot.BotsReadOnly == null) || !Bot.BotsReadOnly.TryGetValue(botName, out Bot? bot)) {
			return (null, BadRequest(new GenericResponse(false, $"Couldn't find bot {botName}.")));
		}

		if (!bot.IsConnectedAndLoggedOn) {
			return (null, BadRequest(new GenericResponse(false, $"Bot {botName} is not connected.")));
		}

		return (bot, null);
	}

	private (UserStatsHandler? Handler, ActionResult<GenericResponse>? Error) FindHandler(string botName, uint appID) {
		if (appID == 0) {
			return (null, BadRequest(new GenericResponse(false, "Invalid appID.")));
		}

		(Bot? bot, ActionResult<GenericResponse>? error) = FindBot(botName);

		if (bot == null) {
			return (null, error);
		}

		if (!SamPlugin.TryGetHandler(bot, out UserStatsHandler? handler)) {
			return (null, BadRequest(new GenericResponse(false, SamPlugin.NoHandler)));
		}

		return (handler, null);
	}
}

public sealed class SamBot {
	[JsonInclude]
	public bool Connected { get; init; }

	[JsonInclude]
	public string Name { get; init; } = "";

	/// <summary>How the bot runs its schedules: queue (one at a time), parallel (several at once) or ask (on each start).</summary>
	[JsonInclude]
	public string ScheduleMode { get; init; } = ScheduleManager.ModeQueue;

	/// <summary>As text: a browser rounds 64-bit numbers, so a Steam ID sent as a number comes out wrong.</summary>
	[JsonInclude]
	public string SteamID { get; init; } = "";
}

public sealed class SamGame {
	[JsonInclude]
	public uint AppID { get; init; }

	[JsonInclude]
	public string Name { get; init; } = "";

	/// <summary>Achievements unlocked, or null when Steam didn't report progress for this game.</summary>
	[JsonInclude]
	public uint? Unlocked { get; init; }

	/// <summary>Achievements the game has, or null when unknown.</summary>
	[JsonInclude]
	public uint? Total { get; init; }

	/// <summary>Completion from 0 to 100, or null when unknown or the game has no achievements.</summary>
	[JsonInclude]
	public float? Percentage { get; init; }
}

public sealed class SamGameDetails {
	[JsonInclude]
	public List<SamAchievement> Achievements { get; init; } = new();

	[JsonInclude]
	public uint AppID { get; init; }

	/// <summary>The latest commit, while it can be reverted; otherwise null.</summary>
	[JsonInclude]
	public SamRevert? Revert { get; internal set; }

	/// <summary>Steam's achievement sets in display order, base game first; empty when the game has none.</summary>
	[JsonInclude]
	public List<SamAchievementSet> Sets { get; init; } = new();

	[JsonInclude]
	public List<SamStat> Stats { get; init; } = new();
}

public sealed class SamAchievementSet {
	[JsonInclude]
	public bool Archived { get; init; }

	/// <summary>The DLC that unlocks the set; 0 for sets every player has.</summary>
	[JsonInclude]
	public uint DlcAppID { get; init; }

	[JsonInclude]
	public int ID { get; init; }

	[JsonInclude]
	public string Name { get; init; } = "";

	/// <summary>False when the bot doesn't own the set's DLC; null when it has no DLC or ownership is unknown.</summary>
	[JsonInclude]
	public bool? Owned { get; init; }
}

public sealed class SamAchievement {
	[JsonInclude]
	public string ApiName { get; init; } = "";

	/// <summary>False when Steam won't unlock it for the bot: archived, or in DLC it doesn't own.</summary>
	[JsonInclude]
	public bool CanUnlock { get; init; } = true;

	[JsonInclude]
	public string Description { get; init; } = "";

	[JsonInclude]
	public bool Hidden { get; init; }

	[JsonInclude]
	public string? IconGrayUrl { get; init; }

	[JsonInclude]
	public string? IconUrl { get; init; }

	[JsonInclude]
	public string Name { get; init; } = "";

	[JsonInclude]
	public bool Protected { get; init; }

	/// <summary>The achievement set it belongs to (see SamGameDetails.Sets); 0 is the base game.</summary>
	[JsonInclude]
	public int SetID { get; init; }

	[JsonInclude]
	public bool Unlocked { get; init; }

	[JsonInclude]
	public long? UnlockTime { get; init; }
}

public sealed class SamStat {
	[JsonInclude]
	public string DisplayName { get; init; } = "";

	[JsonInclude]
	public uint ID { get; init; }

	[JsonInclude]
	public bool IncrementOnly { get; init; }

	[JsonInclude]
	public double? Max { get; init; }

	[JsonInclude]
	public double? Min { get; init; }

	[JsonInclude]
	public string Name { get; init; } = "";

	[JsonInclude]
	public bool Protected { get; init; }

	[JsonInclude]
	public string Type { get; init; } = "";

	[JsonInclude]
	public double? Value { get; init; }
}

public sealed class SamChangesRequest {
	/// <summary>apiName -> true (unlock) / false (lock).</summary>
	[JsonInclude]
	public Dictionary<string, bool>? Achievements { get; init; }

	/// <summary>stat name -> new value.</summary>
	[JsonInclude]
	public Dictionary<string, double>? Stats { get; init; }
}

public sealed class SamRevertRequest {
	/// <summary>The commit to revert (see SamRevert.Id).</summary>
	[JsonInclude]
	public string Id { get; init; } = "";
}

public sealed class SamRevert {
	[JsonInclude]
	public List<SamRevertChange> Changes { get; init; } = new();

	[JsonInclude]
	public string Id { get; init; } = "";

	[JsonInclude]
	public double SecondsLeft { get; init; }

	internal static SamRevert? From(RevertOffer? offer) {
		if (offer == null) {
			return null;
		}

		SamRevert revert = new() { Id = offer.Commit.Id, SecondsLeft = Math.Max(0, offer.TimeLeft.TotalSeconds) };

		foreach (RevertStep step in offer.Steps) {
			revert.Changes.Add(
				new SamRevertChange {
					Name = step.Change.Name,
					IsAchievement = step.Change.IsAchievement,
					From = SamController.Finite(step.From),
					To = SamController.Finite(step.To),
					State = step.State switch {
						RevertState.Reverts => "reverts",
						RevertState.OnlyGoesUp => "only-goes-up",
						RevertState.Refused => "refused",
						_ => "changed"
					}
				}
			);
		}

		return revert;
	}
}

public sealed class SamRevertChange {
	/// <summary>The committed value; for an achievement, 1 is unlocked and 0 locked.</summary>
	[JsonInclude]
	public double? From { get; init; }

	[JsonInclude]
	public bool IsAchievement { get; init; }

	[JsonInclude]
	public string Name { get; init; } = "";

	/// <summary>reverts, or why it stays as it is: changed (since the commit), only-goes-up or refused (by Steam).</summary>
	[JsonInclude]
	public string State { get; init; } = "";

	/// <summary>The value before the commit, which reverting puts back.</summary>
	[JsonInclude]
	public double? To { get; init; }
}

public sealed class SamResetRequest {
	[JsonInclude]
	public bool IncludeAchievements { get; init; }
}

public sealed class SamScheduleRequest {
	[JsonInclude]
	public bool BreakEnabled { get; init; } = true;

	[JsonInclude]
	public double BreakMinutes { get; init; } = 10;

	[JsonInclude]
	public double BreakThresholdHours { get; init; } = 6;

	[JsonInclude]
	public string? GameName { get; init; }

	/// <summary>Play the game, its cards first, while the schedule runs.</summary>
	[JsonInclude]
	public bool Play { get; init; } = true;

	[JsonInclude]
	public string ProfileUrl { get; init; } = "";

	[JsonInclude]
	public double Speed { get; init; } = 1;

	/// <summary>Start right away (otherwise saved paused).</summary>
	[JsonInclude]
	public bool Start { get; init; }

	/// <summary>When the bot is running another schedule: true runs this one alongside it, false queues it, null follows the bot's mode.</summary>
	[JsonInclude]
	public bool? Alongside { get; init; }

	/// <summary>Waits edited in the preview; every other wait stays automatic.</summary>
	[JsonInclude]
	public List<SamScheduleWaitRequest>? Waits { get; init; }
}

public sealed class SamScheduleModeRequest {
	/// <summary>queue, parallel or ask.</summary>
	[JsonInclude]
	public string Mode { get; init; } = "";
}

public sealed class SamSchedulePlayRequest {
	[JsonInclude]
	public bool Play { get; init; }
}

public sealed class SamScheduleWaitRequest {
	/// <summary>The achievement's API name, or null with no Seconds to put every remaining wait back to automatic.</summary>
	[JsonInclude]
	public string? Id { get; init; }

	/// <summary>The new wait, or null for automatic.</summary>
	[JsonInclude]
	public long? Seconds { get; init; }
}

public sealed class SamScheduleItemView {
	[JsonInclude]
	public string Id { get; init; } = "";

	[JsonInclude]
	public string Name { get; init; } = "";

	[JsonInclude]
	public uint SourceTime { get; init; }

	/// <summary>done, next or pending.</summary>
	[JsonInclude]
	public string State { get; init; } = "";

	/// <summary>What the break and speed settings make of the source's wait, whether or not the user edited it.</summary>
	[JsonInclude]
	public long AutomaticWaitSeconds { get; init; }

	/// <summary>The user set this entry's wait.</summary>
	[JsonInclude]
	public bool Edited { get; init; }

	/// <summary>When the schedule unlocked it; null when it's still to come or wasn't recorded.</summary>
	[JsonInclude]
	public DateTime? UnlockedUtc { get; init; }

	/// <summary>Wait after the previous entry: the user's own, or after break/speed adjustment.</summary>
	[JsonInclude]
	public long WaitSeconds { get; init; }

	[JsonInclude]
	public long SourceWaitSeconds { get; init; }
}

public sealed class SamScheduleView {
	[JsonInclude]
	public bool Active { get; init; }

	/// <summary>Running alongside the bot's queue rather than in its lane.</summary>
	[JsonInclude]
	public bool Alongside { get; init; }

	[JsonInclude]
	public uint AppID { get; init; }

	[JsonInclude]
	public string BotName { get; init; } = "";

	[JsonInclude]
	public bool BotOnline { get; init; }

	[JsonInclude]
	public long BreakMinutes { get; init; }

	[JsonInclude]
	public double BreakThresholdHours { get; init; }

	[JsonInclude]
	public DateTime? CompletedUtc { get; init; }

	[JsonInclude]
	public int Count { get; init; }

	[JsonInclude]
	public List<ExcludedAchievement>? Excluded { get; init; }

	[JsonInclude]
	public string GameName { get; init; } = "";

	[JsonInclude]
	public List<SamScheduleItemView>? Items { get; init; }

	[JsonInclude]
	public string? LastError { get; init; }

	/// <summary>Cards the game has left, while ASF farms them.</summary>
	[JsonInclude]
	public int CardsLeft { get; init; }

	[JsonInclude]
	public string? NextName { get; init; }

	/// <summary>The game is played, its cards first, while the schedule runs.</summary>
	[JsonInclude]
	public bool Play { get; init; }

	/// <summary>What the game is doing now: farming, farming-next, playing, checking, in-use or paused-in-asf; null when the schedule isn't playing it.</summary>
	[JsonInclude]
	public string? PlayState { get; init; }

	[JsonInclude]
	public int Position { get; init; }

	/// <summary>1-based place in the bot's queue, or 0 when the schedule isn't queued.</summary>
	[JsonInclude]
	public int QueuePosition { get; init; }

	/// <summary>Seconds of running time left before the next unlock (time only passes while Active and the bot is online).</summary>
	[JsonInclude]
	public long RemainingSeconds { get; init; }

	/// <summary>The source player's Steam ID as text, so the page shows and links it exactly (see <see cref="SamBot.SteamID" />).</summary>
	[JsonInclude]
	public string SourceID { get; init; } = "";

	[JsonInclude]
	public string SourceName { get; init; } = "";

	[JsonInclude]
	public double Speed { get; init; }

	[JsonInclude]
	public long TotalRemainingSeconds { get; init; }

	/// <summary>The game a queued schedule starts after, or null.</summary>
	[JsonInclude]
	public string? WaitsFor { get; init; }

	internal static SamScheduleView From(AchievementSchedule schedule, bool withItems) {
		List<SamScheduleItemView>? items = null;
		long total = schedule.RemainingTicks;

		for (int i = schedule.Position + 1; i < schedule.Items.Count; i++) {
			total += schedule.EffectiveWaitTicks(i);
		}

		if (withItems) {
			items = new List<SamScheduleItemView>(schedule.Items.Count);

			for (int i = 0; i < schedule.Items.Count; i++) {
				ScheduledAchievement item = schedule.Items[i];

				items.Add(
					new SamScheduleItemView {
						Id = item.Id,
						Name = item.Name,
						SourceTime = item.SourceTime,
						State = i < schedule.Position ? "done" : i == schedule.Position ? "next" : "pending",
						AutomaticWaitSeconds = schedule.AutomaticWaitTicks(i) / TimeSpan.TicksPerSecond,
						Edited = item.EditedWaitTicks.HasValue,
						UnlockedUtc = item.UnlockedUtc,
						WaitSeconds = schedule.EffectiveWaitTicks(i) / TimeSpan.TicksPerSecond,
						SourceWaitSeconds = item.WaitTicks / TimeSpan.TicksPerSecond
					}
				);
			}
		}

		bool online = (Bot.BotsReadOnly != null) && Bot.BotsReadOnly.TryGetValue(schedule.BotName, out Bot? bot) && bot.IsConnectedAndLoggedOn;

		(string State, int Cards)? playing = schedule.WantsToPlay ? GamePlayer.StateOf(schedule.BotName, schedule.AppID) : null;

		return new SamScheduleView {
			Active = schedule.Active,
			Alongside = schedule.IsRunning && schedule.Alongside,
			AppID = schedule.AppID,
			BotName = schedule.BotName,
			BotOnline = online,
			BreakMinutes = schedule.BreakTicks / TimeSpan.TicksPerMinute,
			BreakThresholdHours = (double) schedule.BreakThresholdTicks / TimeSpan.TicksPerHour,
			CardsLeft = playing?.Cards ?? 0,
			CompletedUtc = schedule.CompletedUtc,
			Count = schedule.Items.Count,
			Excluded = withItems ? schedule.Excluded : null,
			GameName = schedule.GameName,
			Items = items,
			LastError = schedule.LastError,
			NextName = schedule.IsComplete ? null : schedule.Items[schedule.Position].Name,
			Play = schedule.PlayWhileRunning,
			PlayState = playing?.State,
			Position = schedule.Position,
			QueuePosition = ScheduleManager.QueuePlace(schedule),
			RemainingSeconds = schedule.RemainingTicks / TimeSpan.TicksPerSecond,
			SourceID = schedule.SourceID.ToString(CultureInfo.InvariantCulture),
			SourceName = schedule.SourceName,
			Speed = schedule.SpeedFactor,
			TotalRemainingSeconds = total / TimeSpan.TicksPerSecond,
			WaitsFor = ScheduleManager.WaitsFor(schedule)
		};
	}
}

public sealed class SamInfo {
	[JsonInclude]
	public bool AsfUiIntegrated { get; init; }

	[JsonInclude]
	public bool SchedulingEnabled { get; init; }

	[JsonInclude]
	public string? SchedulingError { get; init; }

	[JsonInclude]
	public string? SchedulesPath { get; init; }

	[JsonInclude]
	public string Version { get; init; } = "";
}
