using System;
using System.Collections.Generic;
using System.Net;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using ArchiSteamFarm.IPC.Controllers.Api;
using ArchiSteamFarm.IPC.Responses;
using ArchiSteamFarm.Steam;
using Microsoft.AspNetCore.Mvc;

namespace ASFSamPlugin.Api;

/// <summary>Backend for the SAM web page (served at /SAM). Lives under /Api so ASF's IPC password protection applies.</summary>
[Route("Api/SAM")]
public sealed class SamController : ArchiController {
	private const string CdnBase = "https://cdn.cloudflare.steamstatic.com/steamcommunity/public/images/apps/";

	/// <summary>Lists ASF bots and whether they're connected.</summary>
	[HttpGet("Bots")]
	[ProducesResponseType<GenericResponse<List<SamBot>>>((int) HttpStatusCode.OK)]
	public ActionResult<GenericResponse> BotsGet() {
		List<SamBot> result = new();

		if (Bot.BotsReadOnly != null) {
			foreach (Bot bot in Bot.BotsReadOnly.Values) {
				result.Add(new SamBot { Name = bot.BotName, SteamID = bot.SteamID, Connected = bot.IsConnectedAndLoggedOn });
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

		Dictionary<uint, string>? owned = await bot.ArchiHandler.GetOwnedGames(bot.SteamID).ConfigureAwait(false);

		if (owned == null) {
			return StatusCode((int) HttpStatusCode.ServiceUnavailable, new GenericResponse(false, "Steam didn't return the owned games list, try again."));
		}

		List<SamGame> result = new(owned.Count);

		foreach (KeyValuePair<uint, string> game in owned) {
			result.Add(new SamGame { AppID = game.Key, Name = game.Value });
		}

		result.Sort(static (left, right) => string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase));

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

		(GameStats? stats, string? failure) = await handler.GetStats(appID, HttpContext.RequestAborted).ConfigureAwait(false);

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
					Unlocked = achievement.Unlocked,
					UnlockTime = achievement.UnlockedAt.HasValue ? new DateTimeOffset(achievement.UnlockedAt.Value, TimeSpan.Zero).ToUnixTimeSeconds() : null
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

		WriteResult result = await handler.Apply(appID, request.Achievements, request.Stats, CancellationToken.None).ConfigureAwait(false);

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

	private static double? Finite(double value) => double.IsNaN(value) || double.IsInfinity(value) ? null : value;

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
			return (null, BadRequest(new GenericResponse(false, "Stats handler is not registered for this bot (restart ASF after installing the plugin).")));
		}

		return (handler, null);
	}
}

public sealed class SamBot {
	[JsonInclude]
	public bool Connected { get; init; }

	[JsonInclude]
	public string Name { get; init; } = "";

	[JsonInclude]
	public ulong SteamID { get; init; }
}

public sealed class SamGame {
	[JsonInclude]
	public uint AppID { get; init; }

	[JsonInclude]
	public string Name { get; init; } = "";
}

public sealed class SamGameDetails {
	[JsonInclude]
	public List<SamAchievement> Achievements { get; init; } = new();

	[JsonInclude]
	public uint AppID { get; init; }

	[JsonInclude]
	public List<SamStat> Stats { get; init; } = new();
}

public sealed class SamAchievement {
	[JsonInclude]
	public string ApiName { get; init; } = "";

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

public sealed class SamResetRequest {
	[JsonInclude]
	public bool IncludeAchievements { get; init; }
}
