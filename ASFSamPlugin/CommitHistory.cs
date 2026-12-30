using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace ASFSamPlugin;

/// <summary>One change Steam accepted: an achievement's (0 or 1) or a stat's raw value before and after.</summary>
internal sealed record CommittedChange(string Id, string Name, bool IsAchievement, uint Before, uint After);

/// <summary>The changes of one commit. The ID tells it from a later commit to the same game, so a page left open can't revert one it never showed.</summary>
internal sealed record Commit(string Id, IReadOnlyList<CommittedChange> Changes, long At);

internal enum RevertState : byte {
	/// <summary>Goes back to its value before the commit.</summary>
	Reverts,

	/// <summary>No longer has the committed value: something else changed it since, so it's left alone.</summary>
	Changed,

	/// <summary>An increment-only stat that went up, which Steam won't lower.</summary>
	OnlyGoesUp,

	/// <summary>Steam wouldn't accept the old value: an achievement in DLC the bot doesn't own, or archived, or a stat outside its limits.</summary>
	Refused
}

/// <summary>What reverting does to one change. From and To are the stat's committed and earlier values (0 or 1 for an achievement).</summary>
internal sealed record RevertStep(CommittedChange Change, RevertState State, double From, double To);

/// <summary>A commit that can still be reverted: what would happen to each change now, and the time left.</summary>
internal sealed record RevertOffer(Commit Commit, IReadOnlyList<RevertStep> Steps, TimeSpan TimeLeft);

/// <summary>Remembers one bot's latest commit per game for five minutes, in memory only.</summary>
internal sealed class CommitHistory {
	internal static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

	private readonly ConcurrentDictionary<uint, Commit> Commits = new();

	// Milliseconds from a clock that never jumps, unlike the time of day
	private readonly Func<long> Clock;

	internal CommitHistory(Func<long>? clock = null) => Clock = clock ?? (static () => Environment.TickCount64);

	/// <summary>Remembers a commit in place of the game's last one.</summary>
	internal void Remember(uint appID, IReadOnlyList<CommittedChange> changes) => Commits[appID] = new Commit(Guid.NewGuid().ToString("N"), changes, Clock());

	internal void Forget(uint appID) => Commits.TryRemove(appID, out _);

	/// <summary>The game's latest commit, or null when there is none or its five minutes are over.</summary>
	internal Commit? Find(uint appID) => Commits.TryGetValue(appID, out Commit? commit) && (TimeLeft(commit) > TimeSpan.Zero) ? commit : null;

	/// <summary>Whether a commit is still the game's latest, even if its time has just run out.</summary>
	internal bool IsLatest(uint appID, Commit commit) => Commits.TryGetValue(appID, out Commit? latest) && (latest.Id == commit.Id);

	internal TimeSpan TimeLeft(Commit commit) => Window - TimeSpan.FromMilliseconds(Clock() - commit.At);

	/// <summary>What reverting a commit would do, given what Steam has now.</summary>
	internal static List<RevertStep> Plan(Commit commit, GameStats stats) {
		ArgumentNullException.ThrowIfNull(commit);
		ArgumentNullException.ThrowIfNull(stats);

		Dictionary<string, AchievementState> achievements = stats.AchievementsByName();
		Dictionary<string, StatState> statistics = stats.StatsByName();
		List<RevertStep> steps = new(commit.Changes.Count);

		foreach (CommittedChange change in commit.Changes) {
			if (change.IsAchievement) {
				steps.Add(new RevertStep(change, achievements.TryGetValue(change.Id, out AchievementState? achievement) ? StateOf(change, achievement) : RevertState.Changed, change.After, change.Before));
			} else if (statistics.TryGetValue(change.Id, out StatState? stat)) {
				steps.Add(new RevertStep(change, StateOf(change, stat, stats), stat.Definition.Decode(change.After), stat.Definition.Decode(change.Before)));
			} else {
				steps.Add(new RevertStep(change, RevertState.Changed, 0, 0));
			}
		}

		return steps;
	}

	private static RevertState StateOf(CommittedChange change, AchievementState achievement) {
		if (achievement.Unlocked != (change.After != 0)) {
			return RevertState.Changed;
		}

		bool unlocks = change.Before != 0;

		return achievement.Definition.IsProtected || (unlocks && !achievement.CanUnlock) ? RevertState.Refused : RevertState.Reverts;
	}

	private static RevertState StateOf(CommittedChange change, StatState stat, GameStats stats) {
		if (stats.RawValue(stat.Definition) != change.After) {
			return RevertState.Changed;
		}

		double before = stat.Definition.Decode(change.Before);

		if (stat.Definition.IncrementOnly && (before < stat.Value)) {
			return RevertState.OnlyGoesUp;
		}

		return UserStatsHandler.ValidateStat(stat, before) == null ? RevertState.Reverts : RevertState.Refused;
	}
}
