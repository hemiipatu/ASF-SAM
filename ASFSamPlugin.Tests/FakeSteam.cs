using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ASFSamPlugin.Tests;

/// <summary>The plugin's handler with a made-up game in place of Steam: reads and writes go to Values, as raw as Steam keeps them.</summary>
internal sealed class FakeSteam : UserStatsHandler {
	internal const uint AppID = 480;
	internal const string First = "ACH_FIRST";
	internal const string Second = "ACH_SECOND";
	internal const string Dlc = "ACH_DLC";
	internal const string Guarded = "ACH_GUARDED";
	internal const string Cogs = "stat_cogs";
	internal const string Runs = "stat_runs";
	internal const string Distance = "stat_distance";
	internal const string Level = "stat_level";
	internal const string Launch = "stat_launch";

	private const uint DlcAppID = 481;
	private const uint Block = 1;

	private static readonly ParsedSchema Schema = new(
		[
			new AchievementDefinition(First, "First Steps", "", "", "", Block, 0, 0, false),
			new AchievementDefinition(Second, "Second Wind", "", "", "", Block, 1, 0, false),
			new AchievementDefinition(Dlc, "Far Shore", "", "", "", Block, 2, 0, false, 3),
			new AchievementDefinition(Guarded, "Founders' Medal", "", "", "", Block, 3, 1, false)
		],
		[
			new StatDefinition(Cogs, "Cogs found", 2, StatKind.Integer, 0, 50, 0, 0, false, 0),
			new StatDefinition(Runs, "Runs completed", 3, StatKind.Integer, 0, int.MaxValue, 0, 0, true, 0),
			new StatDefinition(Distance, "Distance", 4, StatKind.Float, 0, float.MaxValue, 0, 0, false, 0),
			// Its default is below its minimum, so a player who never set it can't get the default back
			new StatDefinition(Level, "Level", 5, StatKind.Integer, 1, 99, 0, 0, false, 0),
			new StatDefinition(Launch, "Launch sessions", 6, StatKind.Integer, 0, 99, 0, 0, false, 1)
		],
		[new AchievementSet(AchievementSet.BaseGameId, "Base game", 0, int.MinValue, false), new AchievementSet(3, "Far Shore", DlcAppID, 1, false)]
	);

	private readonly Switches State;

	/// <summary>Raw values by stat ID, as Steam has them now.</summary>
	internal Dictionary<uint, uint> Values { get; } = new();

	/// <summary>How many writes reached Steam.</summary>
	internal int Writes { get; private set; }

	internal string? Refusal { get; set; }

	/// <summary>Runs once, after the next read and before what follows it.</summary>
	internal Action? AfterRead { get; set; }

	internal TimeSpan Now {
		get => TimeSpan.FromMilliseconds(State.Clock);
		set => State.Clock = (long) value.TotalMilliseconds;
	}

	internal bool OwnsDlc {
		get => State.OwnsDlc;
		set => State.OwnsDlc = value;
	}

	internal FakeSteam() : this(new Switches()) { }

	private FakeSteam(Switches state) : base(_ => state.OwnsDlc, () => state.Clock) => State = state;

	internal bool IsUnlocked(string name) => Read().AchievementsByName()[name].Unlocked;

	internal double ValueOf(string name) => Read().StatsByName()[name].Value;

	/// <summary>Changes the game behind the plugin's back, as playing it would.</summary>
	internal void Play(string name, bool unlocked) {
		AchievementDefinition definition = Read().AchievementsByName()[name].Definition;
		uint value = Values.GetValueOrDefault(Block);
		Values[Block] = unlocked ? value | (1U << definition.Bit) : value & ~(1U << definition.Bit);
	}

	internal void Play(string name, double value) {
		StatDefinition definition = Read().StatsByName()[name].Definition;
		Values[definition.StatId] = definition.Encode(value);
	}

	internal Task<WriteResult> Commit(Dictionary<string, bool>? achievements = null, Dictionary<string, double>? stats = null) => Apply(AppID, achievements, stats, true);

	internal RevertOffer? Offer() => GetRevertOffer(Read());

	internal Task<WriteResult> Revert() => Revert(AppID, Offer()?.Commit.Id);

	internal GameStats Read() {
		Dictionary<uint, uint> values = new(Values);
		uint block = values.GetValueOrDefault(Block);

		return new GameStats(
			AppID, 1, values,
			Schema.Achievements.Select(definition => new AchievementState(definition, (block & (1U << definition.Bit)) != 0, null, Schema.CanUnlock(definition, _ => OwnsDlc))).ToList(),
			Schema.Stats.Select(definition => new StatState(definition, values.TryGetValue(definition.StatId, out uint raw) ? definition.Decode(raw) : definition.DefaultValue)).ToList(),
			Schema
		);
	}

	internal override async Task<(GameStats? Stats, string? Error)> GetStats(uint appID, CancellationToken cancellationToken = default, ulong steamIDForUser = 0, SteamTimings? timings = null) {
		// Answers later, as Steam does, so requests overlap
		await Task.Yield();
		GameStats stats = Read();
		Action? after = AfterRead;
		AfterRead = null;
		after?.Invoke();

		return (stats, null);
	}

	private protected override Task<WriteResult> Store(GameStats stats, Dictionary<uint, uint> values, bool explicitReset, CancellationToken cancellationToken) {
		Writes++;

		if (Refusal != null) {
			return Task.FromResult(new WriteResult(false, Refusal));
		}

		foreach (KeyValuePair<uint, uint> value in values) {
			Values[value.Key] = value.Value;
		}

		return Task.FromResult(new WriteResult(true, "OK"));
	}

	// Apart from the handler, as its base constructor needs them before it exists
	private sealed class Switches {
		internal long Clock { get; set; } = 1_000_000;

		internal bool OwnsDlc { get; set; } = true;
	}
}
