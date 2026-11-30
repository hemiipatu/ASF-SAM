using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Composition;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using ArchiSteamFarm.Core;
using ArchiSteamFarm.Plugins.Interfaces;
using ArchiSteamFarm.Steam;
using ArchiSteamFarm.Steam.Interaction;
using SteamKit2;

namespace ASFSamPlugin;

/// <summary>
///     Brings Steam Achievement Manager style achievement control to ASF bots.
///     Commands:
///     samlist [bots] &lt;appID&gt;
///     samunlock [bots] &lt;appID&gt; &lt;apiName[,apiName...]|all&gt;
///     samlock [bots] &lt;appID&gt; &lt;apiName[,apiName...]|all&gt;
/// </summary>
[Export(typeof(IPlugin))]
internal sealed class SamPlugin : IBot, IBotCommand, IBotSteamClient {
	private static readonly ConcurrentDictionary<Bot, UserStatsHandler> Handlers = new();

	[JsonInclude]
	public string Name => nameof(SamPlugin);

	[JsonInclude]
	public Version Version => typeof(SamPlugin).Assembly.GetName().Version ?? throw new InvalidOperationException(nameof(Version));

	public Task OnLoaded(CancellationToken cancellationToken = default) {
		ASF.ArchiLogger.LogGenericInfo($"{Name} {Version} loaded. Commands: samlist, samunlock, samlock.");

		return Task.CompletedTask;
	}

	public Task OnBotInit(Bot bot, CancellationToken cancellationToken = default) => Task.CompletedTask;

	public Task OnBotDestroy(Bot bot, CancellationToken cancellationToken = default) {
		ArgumentNullException.ThrowIfNull(bot);

		Handlers.TryRemove(bot, out _);

		return Task.CompletedTask;
	}

	public Task OnBotSteamCallbacksInit(Bot bot, CallbackManager callbackManager, CancellationToken cancellationToken = default) => Task.CompletedTask;

	public Task<IReadOnlyCollection<ClientMsgHandler>?> OnBotSteamHandlersInit(Bot bot, CancellationToken cancellationToken = default) {
		ArgumentNullException.ThrowIfNull(bot);

		UserStatsHandler handler = new();
		Handlers[bot] = handler;

		return Task.FromResult<IReadOnlyCollection<ClientMsgHandler>?>([handler]);
	}

	public async Task<string?> OnBotCommand(Bot bot, EBotUserAccess access, string message, string[] args, ulong steamID = 0, CancellationToken cancellationToken = default) {
		ArgumentNullException.ThrowIfNull(bot);
		ArgumentNullException.ThrowIfNull(args);

		if (args.Length == 0) {
			return null;
		}

		string command = args[0].ToUpperInvariant();

		if (command is not ("SAMLIST" or "SAMUNLOCK" or "SAMLOCK")) {
			return null;
		}

		bool isList = command == "SAMLIST";

		// Without a bots argument, the command targets the bot that received it (ASF convention)
		int argsWithoutBots = isList ? 2 : 3;
		string? botNames;
		string[] rest;

		if (args.Length == argsWithoutBots) {
			botNames = null;
			rest = args[1..];
		} else if (args.Length == argsWithoutBots + 1) {
			botNames = args[1];
			rest = args[2..];
		} else {
			return bot.Commands.FormatBotResponse(isList ? "Usage: samlist [bots] <appID>" : $"Usage: {args[0].ToLowerInvariant()} [bots] <appID> <apiName[,apiName...]|all>");
		}

		if (!uint.TryParse(rest[0], NumberStyles.None, CultureInfo.InvariantCulture, out uint appID) || (appID == 0)) {
			return bot.Commands.FormatBotResponse($"Invalid appID: {rest[0]}");
		}

		string? selection = isList ? null : rest[1];

		if (botNames == null) {
			return await Execute(bot, access, appID, command, selection, cancellationToken).ConfigureAwait(false);
		}

		HashSet<Bot>? bots = Bot.GetBots(botNames);

		if ((bots == null) || (bots.Count == 0)) {
			return access >= EBotUserAccess.Owner ? Commands.FormatStaticResponse($"Couldn't find any bot named {botNames}.") : null;
		}

		IList<string?> results = await Utilities.InParallel(bots.Select(target => Execute(target, Commands.GetProxyAccess(target, access, steamID), appID, command, selection, cancellationToken))).ConfigureAwait(false);

		List<string> responses = [.. results.Where(static result => !string.IsNullOrEmpty(result)).Select(static result => result!)];

		return responses.Count > 0 ? string.Join(Environment.NewLine, responses) : null;
	}

	private static async Task<string?> Execute(Bot bot, EBotUserAccess access, uint appID, string command, string? selection, CancellationToken cancellationToken) {
		// Changing account data is a Master-level action, same as ASF's own account-modifying commands
		if (access < EBotUserAccess.Master) {
			return null;
		}

		if (!bot.IsConnectedAndLoggedOn) {
			return bot.Commands.FormatBotResponse("Bot is not connected.");
		}

		if (!Handlers.TryGetValue(bot, out UserStatsHandler? handler)) {
			return bot.Commands.FormatBotResponse("Stats handler is not registered for this bot (restart ASF after installing the plugin).");
		}

		switch (command) {
			case "SAMLIST": {
				(GameStats? stats, string? error) = await handler.GetStats(appID, cancellationToken).ConfigureAwait(false);

				if (stats == null) {
					return bot.Commands.FormatBotResponse($"Failed to read stats for {appID}: {error}");
				}

				if (stats.Achievements.Count == 0) {
					return bot.Commands.FormatBotResponse($"App {appID} has no achievements.");
				}

				StringBuilder builder = new();
				builder.Append(CultureInfo.InvariantCulture, $"App {appID}: {stats.Achievements.Count(static a => a.Unlocked)}/{stats.Achievements.Count} unlocked");

				foreach (AchievementState achievement in stats.Achievements) {
					builder.AppendLine();
					builder.Append(achievement.Unlocked ? "[x] " : "[ ] ");
					builder.Append(achievement.Definition.ApiName);

					if (!string.Equals(achievement.Definition.DisplayName, achievement.Definition.ApiName, StringComparison.Ordinal)) {
						builder.Append(CultureInfo.InvariantCulture, $" ({achievement.Definition.DisplayName})");
					}

					if (achievement.Definition.IsProtected) {
						builder.Append(" [protected]");
					}

					if (achievement.UnlockedAt.HasValue) {
						builder.Append(CultureInfo.InvariantCulture, $" @ {achievement.UnlockedAt.Value:yyyy-MM-dd HH:mm} UTC");
					}
				}

				return bot.Commands.FormatBotResponse(builder.ToString());
			}
			case "SAMUNLOCK":
			case "SAMLOCK": {
				ArgumentException.ThrowIfNullOrEmpty(selection);

				bool all = string.Equals(selection, "all", StringComparison.OrdinalIgnoreCase);
				HashSet<string> names = new(selection.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.OrdinalIgnoreCase);

				string result = await handler.SetAchievements(appID, achievement => all || names.Contains(achievement.Definition.ApiName), command == "SAMUNLOCK", cancellationToken).ConfigureAwait(false);

				return bot.Commands.FormatBotResponse(result);
			}
			default:
				return null;
		}
	}
}
