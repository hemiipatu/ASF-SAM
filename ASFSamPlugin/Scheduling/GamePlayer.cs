using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ArchiSteamFarm.Core;
using ArchiSteamFarm.Steam;
using ArchiSteamFarm.Steam.Cards;
using ArchiSteamFarm.Steam.Data;
using ArchiSteamFarm.Steam.Integration;
using ArchiSteamFarm.Steam.Storage;
using ArchiSteamFarm.Storage;

namespace ASFSamPlugin.Scheduling;

/// <summary>
///     Plays the games of running schedules (<see cref="AchievementSchedule.PlayWhileRunning" />) with ASF's own means: the
///     game goes into the bot's farming queue (fqadd), so ASF farms its cards first; once it has none left, ASF's Play keeps
///     it running, which pauses card farming. When no running schedule wants its game played, only what was done here is
///     undone: the queue entry (fqrm) and the pause (Resume), and ASF carries on as usual. Farming the user paused is left
///     alone. Unlocks never wait for any of this.
/// </summary>
internal static class GamePlayer {
	// What a schedule's game is doing, for the page
	internal const string StateFarming = "farming"; // ASF is farming its cards
	internal const string StateFarmingNext = "farming-next"; // it has cards, but ASF is farming another game first
	internal const string StatePlaying = "playing";
	internal const string StateChecking = "checking"; // waiting for ASF to say whether it has cards, or to settle after a reconnect
	internal const string StateInUse = "in-use"; // the account is playing elsewhere, so the schedule's clock is stopped
	internal const string StateResuming = "resuming"; // the account is free again, but it's too early to play: still stopped
	internal const string StatePaused = "paused-in-asf"; // the user paused farming in ASF

	// Steam's limit for games played at once
	private const byte MaxGames = 32;

	// ASF sends its own idle games shortly after logging on or the account being freed, which would replace ours
	private static readonly TimeSpan SettleDelay = TimeSpan.FromSeconds(10);

	// Sent once more after that, as ASF may hold its own idle games back for longer
	private static readonly TimeSpan RepeatDelay = TimeSpan.FromSeconds(90);

	// ASF rebuilds its list of games to farm now and then: a game has to be missing for this long to count as farmed
	private static readonly TimeSpan MissingDelay = TimeSpan.FromSeconds(30);

	// ASF reports nothing when it can't read the badge pages: then play without knowing
	private static readonly TimeSpan CheckTimeout = TimeSpan.FromMinutes(5);

	// After an unexpected error
	private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(1);

	// Just logged on: Steam may not have said yet whether the account is in use, so it doesn't count as having been in use
	private static readonly TimeSpan LogOnDelay = TimeSpan.FromSeconds(20);

	private static readonly ConcurrentDictionary<string, Player> Players = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>ASF has finished checking for cards: its list is right, or it's idle because there are none.</summary>
	internal static void OnFarmingKnown(Bot bot) => PlayerOf(bot.BotName).FarmingKnown = true;

	/// <summary>What the game of a running schedule is doing, and its cards left; null when nothing is known (yet).</summary>
	internal static (string State, int Cards)? StateOf(string botName, uint appID) => Players.TryGetValue(botName, out Player? player) && player.States.TryGetValue(appID, out (string State, int Cards) state) ? state : null;

	/// <summary>
	///     The clock of a schedule that plays its game stops while the account is used elsewhere, until the game is played
	///     again: nothing unlocks while the user plays something else.
	/// </summary>
	internal static bool Holds(Bot bot, uint appID) => !bot.IsPlayingPossible || OnHold(bot.BotName, appID);

	internal static bool OnHold(string botName, uint appID) => StateOf(botName, appID)?.State is StateInUse or StateResuming;

	/// <summary>Called every second. Each bot has one step running at most, so a slow answer from ASF never piles up.</summary>
	internal static void Tick() {
		if (Bot.BotsReadOnly == null) {
			return;
		}

		foreach (string botName in ScheduleManager.BotsToPlay()) {
			PlayerOf(botName);
		}

		foreach (KeyValuePair<string, Player> entry in Players) {
			Player player = entry.Value;

			if (player.Working || (Environment.TickCount64 < player.RetryAt) || !Bot.BotsReadOnly.TryGetValue(entry.Key, out Bot? bot)) {
				continue;
			}

			player.Working = true;
			_ = Task.Run(() => Run(bot, player));
		}
	}

	private static Player PlayerOf(string botName) => Players.GetOrAdd(botName, static _ => new Player());

	private static async Task Run(Bot bot, Player player) {
		try {
			await Step(bot, player).ConfigureAwait(false);
		} catch (Exception e) {
			player.RetryAt = After(RetryDelay);
			bot.ArchiLogger.LogGenericException(e);
		} finally {
			player.Working = false;
		}
	}

	private static async Task Step(Bot bot, Player player) {
		CardsFarmer farmer = bot.CardsFarmer;

		if (!ReferenceEquals(player.Farmer, farmer)) {
			// The bot was created again, with a farmer that knows nothing of the old one's pause. The first one isn't new:
			// what ASF said about it before this step still holds.
			if (player.Farmer != null) {
				player.PausedFarming = false;
				player.Forget();
			}

			player.Farmer = farmer;
		}

		List<uint> wanted = ScheduleManager.GamesToPlay(bot.BotName, MaxGames, out List<uint> toRemove);

		foreach (uint appID in toRemove) {
			await Command(bot, "fqrm", appID).ConfigureAwait(false);
			bot.ArchiLogger.LogGenericInfo($"SamPlugin: took app {Text(appID)} out of the farming queue again, its schedule no longer plays it");
		}

		player.Queued.RemoveWhere(appID => !wanted.Contains(appID));

		if (wanted.Count == 0) {
			player.Clear();

			if (player.PausedFarming) {
				player.PausedFarming = false;
				player.Forget();

				if (farmer.Paused) {
					bot.Actions.Resume();
					bot.ArchiLogger.LogGenericInfo("SamPlugin: no schedule plays its game any more, ASF's normal farming resumes");
				}
			}
		}

		if (!bot.IsConnectedAndLoggedOn) {
			player.OnlineSince = 0;
			player.Forget();
			player.Clear();

			return;
		}

		if (player.OnlineSince == 0) {
			player.OnlineSince = Environment.TickCount64;
		}

		if (wanted.Count == 0) {
			return;
		}

		if (!bot.IsPlayingPossible) {
			bool loggingOn = Environment.TickCount64 - player.OnlineSince < LogOnDelay.TotalMilliseconds;
			player.WasInUse |= !loggingOn;
			player.Forget();
			player.Show(wanted, StateInUse); // at once: starting a game elsewhere logs the bot off, so this is often just after a reconnect
			player.Held = !loggingOn;

			return;
		}

		if (!player.Settling && (player.SendAt == 0)) {
			// ASF waits this long before it plays anything on an account that was in use, and so do we
			TimeSpan delay = player.WasInUse ? SettleDelay + TimeSpan.FromSeconds(ASF.GlobalConfig?.MinFarmingDelayAfterBlock ?? GlobalConfig.DefaultMinFarmingDelayAfterBlock) : SettleDelay;
			player.WasInUse = false;
			player.Settling = true;
			player.SendAt = After(delay);
			player.CheckUntil = After(CheckTimeout);
		}

		if (player.PausedFarming && !farmer.Paused) {
			// Resumed by the user, or the bot was restarted: farm the cards that may have come up, then play again
			player.FarmFirst();
		}

		if (!player.PausedFarming && farmer.Paused) {
			player.Show(wanted, StatePaused);

			return;
		}

		List<uint> toQueue = wanted.Where(appID => !player.Queued.Contains(appID)).ToList();

		if (toQueue.Count > 0) {
			await Queue(bot, player, toQueue).ConfigureAwait(false);
			player.Show(wanted, StateChecking);

			return;
		}

		if (!player.PausedFarming && !NothingToFarm(farmer, player, wanted)) {
			return;
		}

		await Play(bot, player, wanted).ConfigureAwait(false);
	}

	// Puts the games in the bot's farming queue, so ASF farms their cards before anything else
	private static async Task Queue(Bot bot, Player player, List<uint> toQueue) {
		foreach (uint appID in toQueue) {
			// ASF answers a second fqadd differently only if the first one added the game. The answers are translated, so
			// they're compared with each other. A game the user queued themselves is never taken out again.
			string? first = await Command(bot, "fqadd", appID).ConfigureAwait(false);
			string? second = await Command(bot, "fqadd", appID).ConfigureAwait(false);

			if (!string.Equals(first, second, StringComparison.Ordinal)) {
				ScheduleManager.SetInFarmingQueue(bot.BotName, appID);
			}

			player.Queued.Add(appID);
		}

		player.MissingSince = 0;

		if (player.PausedFarming) {
			// Playing other schedules' games: let ASF look for the new one's cards first
			player.FarmFirst();
			bot.Actions.Resume();
		} else if (bot.CardsFarmer.NowFarming || bot.BotConfig.FarmingPreferences.HasFlag(BotConfig.EFarmingPreferences.FarmPriorityQueueOnly)) {
			player.CheckAgain(); // fqadd made ASF start over
		}
	}

	// False while ASF farms the games' cards, or hasn't said yet whether they have any
	private static bool NothingToFarm(CardsFarmer farmer, Player player, List<uint> wanted) {
		Dictionary<uint, int> cards = new();

		foreach (Game game in farmer.GamesToFarmReadOnly.Where(game => (game.CardsRemaining > 0) && wanted.Contains(game.AppID))) {
			cards[game.AppID] = game.CardsRemaining;
		}

		if (farmer.NowFarming) {
			if (cards.Count > 0) {
				HashSet<uint> current = [.. farmer.CurrentGamesFarmingReadOnly.Select(static game => game.AppID)];
				Dictionary<uint, (string State, int Cards)> states = new();

				foreach (uint appID in wanted) {
					int left = cards.GetValueOrDefault(appID);
					states[appID] = (current.Contains(appID) ? StateFarming : StateFarmingNext, left);
				}

				player.MissingSince = 0;
				player.States = states;
				player.Held = false;

				return false;
			}

			if (player.MissingSince == 0) {
				player.MissingSince = Environment.TickCount64;
			}

			if (Environment.TickCount64 - player.MissingSince >= MissingDelay.TotalMilliseconds) {
				return true;
			}
		} else {
			player.MissingSince = 0;

			if (player.FarmingKnown || (Environment.TickCount64 >= player.CheckUntil)) {
				return true;
			}
		}

		player.Show(wanted, StateChecking);

		return false;
	}

	private static async Task Play(Bot bot, Player player, List<uint> wanted) {
		bool due = (player.SendAt > 0) && (Environment.TickCount64 >= player.SendAt);

		if (player.Settling && !due) {
			player.Show(wanted, StateChecking);

			return;
		}

		bool changed = (player.Sent == null) || !player.Sent.SequenceEqual(wanted);

		if (due || changed) {
			// Set first: Play pauses farming before it sends anything, and that pause is ours to lift
			player.PausedFarming = true;
			(bool success, string message) = await bot.Actions.Play(wanted).ConfigureAwait(false);

			if (!success) {
				player.PausedFarming = bot.CardsFarmer.Paused;
				bot.ArchiLogger.LogGenericWarning($"SamPlugin: couldn't play the scheduled games: {message}");

				return;
			}

			if (changed) {
				bot.ArchiLogger.LogGenericInfo($"SamPlugin: playing {string.Join(", ", wanted.Select(Text))} while scheduled achievements unlock");
			}

			player.Sent = wanted;
			player.SendAt = player.Settling ? After(RepeatDelay) : due ? long.MaxValue : player.SendAt;
			player.Settling = false;
		}

		player.Show(wanted, StatePlaying);
	}

	private static Task<string?> Command(Bot bot, string command, uint appID) => bot.Commands.Response(EAccess.Master, $"{command} {Text(appID)}");

	private static string Text(uint appID) => appID.ToString(CultureInfo.InvariantCulture);

	private static long After(TimeSpan delay) => Environment.TickCount64 + (long) delay.TotalMilliseconds;

	// One bot's state. Only its own step changes it, except FarmingKnown (ASF's events); times are Environment.TickCount64.
	private sealed class Player {
		internal static readonly Dictionary<uint, (string State, int Cards)> NoStates = new();

		internal CardsFarmer? Farmer;
		internal volatile bool Working;
		internal volatile bool FarmingKnown;
		internal bool PausedFarming; // card farming is paused by our Play, not by the user
		internal bool WasInUse;
		internal bool Held; // was in use, and nothing is played or farmed again yet
		internal bool Settling; // online, but it's too early to play
		internal long OnlineSince;
		internal long SendAt; // send the games (again) at this time; 0: not settled yet, MaxValue: only when they change
		internal long CheckUntil;
		internal long MissingSince;
		internal long RetryAt;
		internal List<uint>? Sent;
		internal readonly HashSet<uint> Queued = [];
		internal volatile Dictionary<uint, (string State, int Cards)> States = NoStates;

		internal void CheckAgain() {
			FarmingKnown = false;
			CheckUntil = After(CheckTimeout);
		}

		// Card farming goes on, or is about to: whatever we played makes way until ASF has looked for cards
		internal void FarmFirst() {
			PausedFarming = false;
			Sent = null;
			MissingSince = 0;
			CheckAgain();
		}

		// Nothing to show: no games to play, or the bot is offline
		internal void Clear() {
			States = NoStates;
			Held = false;
		}

		// Offline or in use: whatever was sent is gone, and ASF will look for cards again
		internal void Forget() {
			FarmingKnown = false;
			Settling = false;
			SendAt = 0;
			MissingSince = 0;
			Sent = null;
		}

		internal void Show(List<uint> wanted, string state) {
			if (Held && (state == StateChecking)) {
				state = StateResuming;
			} else {
				Held = state == StateInUse;
			}

			Dictionary<uint, (string State, int Cards)> states = new();

			foreach (uint appID in wanted) {
				states[appID] = (state, 0);
			}

			States = states;
		}
	}
}
