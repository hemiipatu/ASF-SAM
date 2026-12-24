// Ported from Steam Achievement Manager (SAM.Game/ScheduleTiming.cs and ScheduleDialog.cs; gibbed's SAM and
// hemiipatu's fork), Copyright (c) 2024 Rick (gibbed), zlib License. Altered: rewritten for ArchiSteamFarm.
// See THIRD-PARTY-NOTICES.md.

using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace ASFSamPlugin.Scheduling;

// Port of SAM.Game ScheduleTiming.cs: a schedule replays another player's unlock order and the gaps between
// their unlock times. Persisted as JSON, one file per bot + app.

public sealed class ScheduledAchievement {
	[JsonInclude]
	public string Id { get; set; } = "";

	[JsonInclude]
	public string Name { get; set; } = "";

	/// <summary>Source player's unlock time (unix seconds).</summary>
	[JsonInclude]
	public uint SourceTime { get; set; }

	/// <summary>Exact gap after the previous entry in the source's timeline (0 for the first entry).</summary>
	[JsonInclude]
	public long WaitTicks { get; set; }

	/// <summary>A wait the user set for this entry, used as it is instead of the break and speed settings; null = automatic. Files from before it existed load as null.</summary>
	[JsonInclude]
	public long? EditedWaitTicks { get; set; }

	/// <summary>When the schedule unlocked it; null while it's still to come, and for unlocks from before this was kept.</summary>
	[JsonInclude]
	public DateTime? UnlockedUtc { get; set; }
}

public sealed class ExcludedAchievement {
	[JsonInclude]
	public string Id { get; set; } = "";

	[JsonInclude]
	public string Name { get; set; } = "";

	/// <summary>already-unlocked, protected, unavailable (DLC not owned, or archived) or missing-time.</summary>
	[JsonInclude]
	public string Reason { get; set; } = "";
}

public sealed class AchievementSchedule {
	/// <summary>Limits for the timing settings (same as SAM).</summary>
	internal const double MaxSpeedFactor = 1000.0;

	/// <summary>Limits for edited waits (same as SAM). The first entry may be 0; the others keep a gap, so Steam isn't sent one unlock right after another.</summary>
	internal const long MinEditedWaitSeconds = 5;

	internal const long MaxEditedWaitSeconds = 3650L * 24 * 60 * 60;

	[JsonInclude]
	public uint AppID { get; set; }

	[JsonInclude]
	public string BotName { get; set; } = "";

	[JsonInclude]
	public string GameName { get; set; } = "";

	[JsonInclude]
	public ulong SourceID { get; set; }

	[JsonInclude]
	public string SourceName { get; set; } = "";

	/// <summary>Index of the next entry to unlock.</summary>
	[JsonInclude]
	public int Position { get; set; }

	/// <summary>Running time accumulated towards the current entry's wait. Only counts while the schedule runs, the bot is online and it isn't on hold (see <see cref="GamePlayer.Holds" />).</summary>
	[JsonInclude]
	public long ElapsedTicks { get; set; }

	/// <summary>True while the user wants it to run: set by Start, cleared by Pause, completion, delete or a Steam error.</summary>
	[JsonInclude]
	public bool Active { get; set; }

	/// <summary>Gaps longer than this (0 = off) are treated as the player taking a break and shortened to BreakTicks.</summary>
	[JsonInclude]
	public long BreakThresholdTicks { get; set; }

	[JsonInclude]
	public long BreakTicks { get; set; }

	/// <summary>Every other gap is divided by this (1 = real time).</summary>
	[JsonInclude]
	public double SpeedFactor { get; set; } = 1.0;

	[JsonInclude]
	public string? LastError { get; set; }

	[JsonInclude]
	public DateTime CreatedUtc { get; set; }

	[JsonInclude]
	public DateTime? CompletedUtc { get; set; }

	[JsonInclude]
	public List<ScheduledAchievement> Items { get; set; } = new();

	[JsonInclude]
	public List<ExcludedAchievement> Excluded { get; set; } = new();

	/// <summary>
	///     Place in its bot's queue: 0 = not queued; otherwise queued schedules start in ascending order, one at a time,
	///     when the bot's running schedule completes or is deleted. Files from before queues load as 0.
	/// </summary>
	[JsonInclude]
	public long QueueOrder { get; set; }

	/// <summary>
	///     Started to run alongside the bot's queue (Run alongside, or several at once): it doesn't hold the queue up, and
	///     finishing it doesn't move the queue on. Set again on every start.
	/// </summary>
	[JsonInclude]
	public bool Alongside { get; set; }

	/// <summary>Play the game while the schedule runs, its cards first (see <see cref="GamePlayer" />). Files from before it existed load as false.</summary>
	[JsonInclude]
	public bool PlayWhileRunning { get; set; }

	/// <summary>The plugin put the game in ASF's farming queue, so it takes it out again. Kept in the file, as ASF keeps its queue over restarts too.</summary>
	[JsonInclude]
	public bool InFarmingQueue { get; set; }

	internal bool WantsToPlay => PlayWhileRunning && IsRunning;

	internal bool IsComplete => Position >= Items.Count;

	internal bool IsRunning => Active && !IsComplete;

	/// <summary>Running in the bot's queue lane: the queue moves on when no schedule of the bot is in it.</summary>
	internal bool IsInLane => IsRunning && !Alongside;

	internal bool IsQueued => (QueueOrder > 0) && !Active && !IsComplete;

	internal long EffectiveWaitTicks(int index) => Items[index].EditedWaitTicks ?? AutomaticWaitTicks(index);

	/// <summary>The entry's wait from the source's gap and the break and speed settings, whether or not the user edited it.</summary>
	internal long AutomaticWaitTicks(int index) {
		long gap = Items[index].WaitTicks;

		if ((BreakThresholdTicks > 0) && (gap > BreakThresholdTicks)) {
			return Math.Min(gap, BreakTicks);
		}

		return SpeedFactor > 1.0 ? (long) (gap / SpeedFactor) : gap;
	}

	internal bool HasValidSettings() =>
		(BreakThresholdTicks >= 0) && (BreakTicks >= 0) &&
		((BreakThresholdTicks == 0) || (BreakTicks <= BreakThresholdTicks)) &&
		(SpeedFactor >= 1.0) && (SpeedFactor <= MaxSpeedFactor);

	internal static bool IsValidEditedWait(int index, long seconds) => (seconds >= (index == 0 ? 0 : MinEditedWaitSeconds)) && (seconds <= MaxEditedWaitSeconds);

	internal static string EditedWaitLimits(int index) => index == 0 ? "The wait must be between 0 seconds and 3650 days." : $"The wait must be between {MinEditedWaitSeconds} seconds and 3650 days.";

	/// <summary>
	///     Sets the waits edited in the preview of a schedule that isn't saved yet. The schedule is built again on saving, so
	///     an entry that has dropped out of it since (such as one the bot unlocked meanwhile) is skipped. Returns an error, or null.
	/// </summary>
	internal string? ApplyEditedWaits(IReadOnlyDictionary<string, long> waits) {
		for (int i = 0; i < Items.Count; i++) {
			if (!waits.TryGetValue(Items[i].Id, out long seconds)) {
				continue;
			}

			if (!IsValidEditedWait(i, seconds)) {
				return $"{Items[i].Name}: {EditedWaitLimits(i)}";
			}

			Items[i].EditedWaitTicks = seconds * TimeSpan.TicksPerSecond;
		}

		return null;
	}

	internal bool HasValidEditedWaits() {
		for (int i = 0; i < Items.Count; i++) {
			if ((Items[i].EditedWaitTicks is long ticks) && !IsValidEditedWait(i, ticks / TimeSpan.TicksPerSecond)) {
				return false;
			}
		}

		return true;
	}

	internal long RemainingTicks => IsComplete ? 0 : Math.Max(0, EffectiveWaitTicks(Position) - ElapsedTicks);
}

/// <summary>How one bot runs its schedules; stored in schedules/bots.settings.</summary>
public sealed class BotScheduleSetting {
	[JsonInclude]
	public string BotName { get; set; } = "";

	/// <summary>queue (one at a time), parallel (several at once) or ask (the page asks on each start).</summary>
	[JsonInclude]
	public string Mode { get; set; } = "";
}

public sealed class BotScheduleSettings {
	[JsonInclude]
	public List<BotScheduleSetting> Bots { get; set; } = new();
}

internal static class ScheduleTiming {
	/// <summary>Sorts by source unlock time (then id) and stores each gap to the previous entry; the first entry waits 0.</summary>
	internal static List<ScheduledAchievement> Order(List<ScheduledAchievement> entries) {
		List<ScheduledAchievement> items = new(entries);

		items.Sort(
			static (left, right) => {
				int result = left.SourceTime.CompareTo(right.SourceTime);

				return result != 0 ? result : string.CompareOrdinal(left.Id, right.Id);
			}
		);

		for (int i = 0; i < items.Count; i++) {
			items[i].WaitTicks = i == 0 ? 0 : TimeSpan.FromSeconds((long) items[i].SourceTime - items[i - 1].SourceTime).Ticks;
		}

		return items;
	}
}
