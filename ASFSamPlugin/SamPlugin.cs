using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Composition;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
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
///     samschedule [bots]
///     samhelp
/// </summary>
[Export(typeof(IPlugin))]
internal sealed partial class SamPlugin : IBot, IBotCardsFarmerInfo, IBotCommand, IBotSteamClient, IGitHubPluginUpdates, IWebInterface {
	/// <summary>The answer when a bot has no <see cref="UserStatsHandler" />.</summary>
	internal const string NoHandler = "Stats handler is not registered for this bot (restart ASF after installing the plugin).";

	private static readonly ConcurrentDictionary<Bot, UserStatsHandler> Handlers = new();

	[JsonInclude]
	public string Name => nameof(SamPlugin);

	/// <summary>Static web page shipped next to the DLL in the "www" folder.</summary>
	public string PhysicalPath => "www";

	/// <summary>The page is served at http://&lt;asf&gt;:1242/SAM/</summary>
	[JsonInclude]
	public string WebPath => "/SAM";

	[JsonInclude]
	public Version Version => typeof(SamPlugin).Assembly.GetName().Version ?? throw new InvalidOperationException(nameof(Version));

	public Task OnLoaded(CancellationToken cancellationToken = default) {
		string? pluginDirectory = PluginFiles.PluginDirectory;

		if (pluginDirectory != null) {
			try {
				Scheduling.ScheduleManager.Start(pluginDirectory);
			} catch (Exception e) {
				// e.g. the plugin folder isn't writable; everything except scheduling keeps working
				ASF.ArchiLogger.LogGenericWarning($"{Name}: scheduling disabled, couldn't use {Path.Join(pluginDirectory, PluginFiles.SchedulesFolder)}: {e.Message}");
			}
		}

		ASF.ArchiLogger.LogGenericInfo($"{Name} {Version} loaded. Commands: samhelp, samlist, samunlock, samlock, samschedule. Web page: /SAM");

		return Task.CompletedTask;
	}

	public Task OnBotInit(Bot bot, CancellationToken cancellationToken = default) => Task.CompletedTask;

	internal static bool TryGetHandler(Bot bot, [NotNullWhen(true)] out UserStatsHandler? handler) => Handlers.TryGetValue(bot, out handler);

	public Task OnBotDestroy(Bot bot, CancellationToken cancellationToken = default) {
		ArgumentNullException.ThrowIfNull(bot);

		Handlers.TryRemove(bot, out _);

		return Task.CompletedTask;
	}

	/// <summary>Farmed everything, or there was nothing to farm.</summary>
	public Task OnBotFarmingFinished(Bot bot, bool farmedSomething, CancellationToken cancellationToken = default) => OnBotFarmingStarted(bot, cancellationToken);

	public Task OnBotFarmingStarted(Bot bot, CancellationToken cancellationToken = default) {
		ArgumentNullException.ThrowIfNull(bot);

		Scheduling.GamePlayer.OnFarmingKnown(bot);

		return Task.CompletedTask;
	}

	public Task OnBotFarmingStopped(Bot bot, CancellationToken cancellationToken = default) => Task.CompletedTask;

	public Task OnBotSteamCallbacksInit(Bot bot, CallbackManager callbackManager, CancellationToken cancellationToken = default) => Task.CompletedTask;

	public Task<IReadOnlyCollection<ClientMsgHandler>?> OnBotSteamHandlersInit(Bot bot, CancellationToken cancellationToken = default) {
		ArgumentNullException.ThrowIfNull(bot);

		UserStatsHandler handler = new(appID => DlcOwnership.Owns(bot, appID));
		Handlers[bot] = handler;

		return Task.FromResult<IReadOnlyCollection<ClientMsgHandler>?>([handler]);
	}

	public async Task<string?> OnBotCommand(Bot bot, EBotUserAccess access, string message, string[] args, ulong steamID = 0, CancellationToken cancellationToken = default) {
		ArgumentNullException.ThrowIfNull(bot);
		ArgumentNullException.ThrowIfNull(args);

		try {
			return await HandleCommand(bot, access, args, steamID).ConfigureAwait(false);
		} catch (Exception e) {
			// If any plugin throws, ASF drops every plugin's reply and answers "Unknown command!", so never let exceptions escape
			bot.ArchiLogger.LogGenericException(e);

			return access >= EBotUserAccess.Master ? bot.Commands.FormatBotResponse($"{nameof(SamPlugin)} error: {e.GetType().Name}: {e.Message}") : null;
		}
	}

	private async Task<string?> HandleCommand(Bot bot, EBotUserAccess access, string[] args, ulong steamID) {
		if (args.Length == 0) {
			return null;
		}

		string command = args[0].ToUpperInvariant();

		if (command == "SAMHELP") {
			// As ASF's own help: anyone who can message the bot gets here, so strangers get no answer
			if (access < EBotUserAccess.FamilySharing) {
				return null;
			}

			return bot.Commands.FormatBotResponse(
				$"{Name} {Version}" + Environment.NewLine +
				"samlist [bots] <appID> - list achievements ([x] = unlocked)" + Environment.NewLine +
				"samunlock [bots] <appID> <apiName[,apiName...]|all> - unlock" + Environment.NewLine +
				"samlock [bots] <appID> <apiName[,apiName...]|all> - lock" + Environment.NewLine +
				"samschedule [bots] - status of achievement schedules, each bot's running one first, then its queue and any running alongside it (manage them on the /SAM web page)" + Environment.NewLine +
				"Protected achievements are never changed."
			);
		}

		if (command == "SAMSCHEDULE") {
			string? filter = args.Length > 1 ? args[1] : null;
			HashSet<Bot>? filterBots = filter != null ? Bot.GetBots(filter) : null;
			StringBuilder status = new();

			foreach (Scheduling.AchievementSchedule schedule in Scheduling.ScheduleManager.List()) {
				if ((filterBots != null) && !filterBots.Any(candidate => string.Equals(candidate.BotName, schedule.BotName, StringComparison.OrdinalIgnoreCase))) {
					continue;
				}

				// Master of one bot isn't Master of the others; a schedule whose bot is gone is the owner's to see
				if ((Bot.BotsReadOnly != null) && Bot.BotsReadOnly.TryGetValue(schedule.BotName, out Bot? target) ? Commands.GetProxyAccess(target, access, steamID) < EBotUserAccess.Master : access < EBotUserAccess.Owner) {
					continue;
				}

				string state = schedule.IsComplete ? "complete"
					: schedule.Active ? (schedule.Alongside ? "running alongside the queue" : "running") + (schedule.WantsToPlay && Scheduling.GamePlayer.OnHold(schedule.BotName, schedule.AppID) ? ", on hold while the account is used elsewhere" : "")
					: schedule.IsQueued ? "queued #" + Scheduling.ScheduleManager.QueuePlace(schedule).ToString(CultureInfo.InvariantCulture)
					: schedule.LastError != null ? "paused (error: " + schedule.LastError + ")" : "paused";
				status.AppendLine();
				status.Append(schedule.BotName).Append(" app ").Append(schedule.AppID.ToString(CultureInfo.InvariantCulture));

				if (schedule.GameName.Length > 0) {
					status.Append(" (").Append(schedule.GameName).Append(')');
				}

				status.Append(": ").Append(schedule.Position.ToString(CultureInfo.InvariantCulture)).Append('/').Append(schedule.Items.Count.ToString(CultureInfo.InvariantCulture)).Append(", ").Append(state);

				if (!schedule.IsComplete) {
					status.Append(", next ").Append(schedule.Items[schedule.Position].Name);
					status.Append(schedule.IsQueued ? " when its turn comes" : " in " + TimeSpan.FromTicks(schedule.RemainingTicks).ToString(@"d\.hh\:mm\:ss", CultureInfo.InvariantCulture));
				}
			}

			if (status.Length == 0) {
				return access >= EBotUserAccess.Master ? bot.Commands.FormatBotResponse("No schedules. Create one on the /SAM web page.") : null;
			}

			return bot.Commands.FormatBotResponse("Schedules:" + status);
		}

		if (command is not ("SAMLIST" or "SAMUNLOCK" or "SAMLOCK")) {
			return null;
		}

		bool isList = command == "SAMLIST";

		// Without a bots argument, the command targets the bot that received it (ASF convention)
		int appIDIndex = args.Length - (isList ? 1 : 2);

		if (appIDIndex is not (1 or 2)) {
			return access < EBotUserAccess.Master ? null : bot.Commands.FormatBotResponse(isList ? "Usage: samlist [bots] <appID>" : $"Usage: {args[0].ToLowerInvariant()} [bots] <appID> <apiName[,apiName...]|all>");
		}

		if (!uint.TryParse(args[appIDIndex], NumberStyles.None, CultureInfo.InvariantCulture, out uint appID) || (appID == 0)) {
			return access < EBotUserAccess.Master ? null : bot.Commands.FormatBotResponse($"Invalid appID: {args[appIDIndex]}");
		}

		string? botNames = appIDIndex == 2 ? args[1] : null;
		string? selection = isList ? null : args[appIDIndex + 1];

		if (botNames == null) {
			return await Execute(bot, access, appID, command, selection).ConfigureAwait(false);
		}

		HashSet<Bot>? bots = Bot.GetBots(botNames);

		if ((bots == null) || (bots.Count == 0)) {
			return access >= EBotUserAccess.Owner ? Commands.FormatStaticResponse($"Couldn't find any bot named {botNames}.") : null;
		}

		IList<string?> results = await Utilities.InParallel(bots.Select(target => Execute(target, Commands.GetProxyAccess(target, access, steamID), appID, command, selection))).ConfigureAwait(false);

		List<string> responses = [.. results.Where(static result => !string.IsNullOrEmpty(result)).Select(static result => result!)];

		return responses.Count > 0 ? string.Join(Environment.NewLine, responses) : null;
	}

	private static async Task<string?> Execute(Bot bot, EBotUserAccess access, uint appID, string command, string? selection) {
		// Changing account data is a Master-level action, same as ASF's own account-modifying commands
		if (access < EBotUserAccess.Master) {
			bot.ArchiLogger.LogGenericDebug($"SamPlugin: {command} ignored, access {access} is below Master");

			return null;
		}

		bot.ArchiLogger.LogGenericInfo($"SamPlugin: {command} app {appID}{(selection != null ? $" {selection}" : "")}");

		try {
			return await ExecuteCore(bot, appID, command, selection).ConfigureAwait(false);
		} catch (Exception e) {
			// Surface failures instead of letting ASF swallow them as an empty reply
			bot.ArchiLogger.LogGenericException(e);

			return bot.Commands.FormatBotResponse($"{command} failed: {e.GetType().Name}: {e.Message}");
		}
	}

	private static async Task<string?> ExecuteCore(Bot bot, uint appID, string command, string? selection) {
		if (!bot.IsConnectedAndLoggedOn) {
			return bot.Commands.FormatBotResponse("Bot is not connected.");
		}

		if (!TryGetHandler(bot, out UserStatsHandler? handler)) {
			return bot.Commands.FormatBotResponse(NoHandler);
		}

		switch (command) {
			case "SAMLIST": {
				(GameStats? stats, string? error) = await handler.GetStats(appID).ConfigureAwait(false);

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

					AchievementSet? set = stats.Schema.SetOf(achievement.Definition);

					if (set is { Id: not AchievementSet.BaseGameId }) {
						builder.Append(CultureInfo.InvariantCulture, $" [{set.Name}]");
					}

					if (achievement.Definition.IsProtected) {
						builder.Append(" [protected]");
					} else if (!achievement.Unlocked && !achievement.CanUnlock) {
						builder.Append(" [can't unlock: DLC not owned, or archived]");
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

				string result = await handler.SetAchievements(appID, achievement => all || names.Contains(achievement.Definition.ApiName), command == "SAMUNLOCK").ConfigureAwait(false);

				return bot.Commands.FormatBotResponse(result);
			}
			default:
				return null;
		}
	}
}
