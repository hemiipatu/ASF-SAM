using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static ASFSamPlugin.Tests.FakeSteam;

namespace ASFSamPlugin.Tests;

[TestClass]
public sealed class RevertTests {
	private readonly FakeSteam Steam = new();

	private RevertState StateOf(string id) => Steam.Offer()!.Steps.Single(step => step.Change.Id == id).State;

	[TestMethod]
	public async Task PutsEverythingBackInOneWrite() {
		Steam.Play(Second, true);
		Steam.Play(Cogs, 37);
		Steam.Play(Distance, 612.4);
		uint distance = Steam.Values[4];

		await Steam.Commit(new() { [First] = true, [Second] = false }, new() { [Cogs] = 50, [Distance] = 1000.25 });
		Assert.IsTrue(Steam.IsUnlocked(First));
		Assert.AreEqual(50, Steam.ValueOf(Cogs));

		WriteResult result = await Steam.Revert();

		Assert.IsTrue(result.Success, result.Message);
		Assert.AreEqual("Reverted 4 changes.", result.Message);
		Assert.IsFalse(Steam.IsUnlocked(First));
		Assert.IsTrue(Steam.IsUnlocked(Second));
		Assert.AreEqual(37, Steam.ValueOf(Cogs));
		Assert.AreEqual(distance, Steam.Values[4], "a float must come back bit for bit");
		Assert.AreEqual(2, Steam.Writes);
	}

	[TestMethod]
	public async Task WorksOnlyOnce() {
		await Steam.Commit(new() { [First] = true });
		string id = Steam.Offer()!.Commit.Id;

		Assert.IsTrue((await Steam.Revert(AppID, id)).Success);
		Assert.IsNull(Steam.Offer());
		Assert.IsFalse((await Steam.Revert(AppID, id)).Success);
	}

	[TestMethod]
	public async Task PressedTwiceAtOnceWritesOnce() {
		await Steam.Commit(new() { [First] = true });
		string id = Steam.Offer()!.Commit.Id;

		WriteResult[] results = await Task.WhenAll(Steam.Revert(AppID, id), Steam.Revert(AppID, id));

		Assert.AreEqual(1, results.Count(static result => result.Success));
		Assert.AreEqual(2, Steam.Writes);
	}

	[TestMethod]
	public async Task LastsFiveMinutes() {
		TimeSpan start = Steam.Now;
		await Steam.Commit(new() { [First] = true });
		string id = Steam.Offer()!.Commit.Id;

		Steam.Now = start + TimeSpan.FromSeconds(299);
		Assert.AreEqual(TimeSpan.FromSeconds(1), Steam.Offer()!.TimeLeft);

		Steam.Now = start + TimeSpan.FromMinutes(5);
		Assert.IsNull(Steam.Offer());
		Assert.IsFalse((await Steam.Revert(AppID, id)).Success);
		Assert.IsTrue(Steam.IsUnlocked(First));
	}

	[TestMethod]
	public async Task PressedInTimeCountsEvenIfSteamIsSlow() {
		TimeSpan start = Steam.Now;
		await Steam.Commit(new() { [First] = true });
		string id = Steam.Offer()!.Commit.Id;

		Steam.Now = start + TimeSpan.FromSeconds(299);
		Steam.AfterRead = () => Steam.Now = start + TimeSpan.FromSeconds(310);

		Assert.IsTrue((await Steam.Revert(AppID, id)).Success);
		Assert.IsFalse(Steam.IsUnlocked(First));
	}

	[TestMethod]
	public async Task LeavesWhatChangedSince() {
		Steam.Play(Cogs, 10);
		await Steam.Commit(new() { [First] = true, [Second] = true }, new() { [Cogs] = 20 });
		Steam.Play(Second, false);
		Steam.Play(Cogs, 21);

		Assert.AreEqual(RevertState.Reverts, StateOf(First));
		Assert.AreEqual(RevertState.Changed, StateOf(Second));
		Assert.AreEqual(RevertState.Changed, StateOf(Cogs));

		WriteResult result = await Steam.Revert();

		Assert.AreEqual("Reverted 1 change. Left 2 as they are.", result.Message);
		Assert.IsFalse(Steam.IsUnlocked(First));
		Assert.AreEqual(21, Steam.ValueOf(Cogs));
	}

	[TestMethod]
	public async Task LeavesUnlocksAScheduleMadeSince() {
		Steam.Play(First, true);
		await Steam.Commit(new() { [First] = false });
		await Steam.Commit(new() { [Second] = true });

		// A schedule unlocks through Apply too, but isn't something the user can revert
		await Steam.Apply(AppID, new Dictionary<string, bool> { [First] = true }, null);
		await Steam.Revert();

		Assert.IsTrue(Steam.IsUnlocked(First));
		Assert.IsFalse(Steam.IsUnlocked(Second));
	}

	[TestMethod]
	public async Task StatsThatOnlyGoUpStay() {
		Steam.Play(Runs, 128);
		await Steam.Commit(new() { [First] = true }, new() { [Runs] = 130 });

		Assert.AreEqual(RevertState.OnlyGoesUp, StateOf(Runs));
		Assert.IsTrue((await Steam.Revert()).Success);
		Assert.AreEqual(130, Steam.ValueOf(Runs));
		Assert.IsFalse(Steam.IsUnlocked(First));
	}

	[TestMethod]
	public async Task NotOfferedWhenNothingCanGoBack() {
		await Steam.Commit(stats: new() { [Runs] = 5 });

		Assert.IsNull(Steam.Offer());
	}

	[TestMethod]
	public async Task LeavesWhatSteamWontUnlockAgain() {
		Steam.OwnsDlc = false;
		Steam.Play(Dlc, true);
		await Steam.Commit(new() { [Dlc] = false, [First] = true });

		Assert.AreEqual(RevertState.Refused, StateOf(Dlc));
		Assert.IsTrue((await Steam.Revert()).Success);
		Assert.IsFalse(Steam.IsUnlocked(Dlc));
		Assert.IsFalse(Steam.IsUnlocked(First));
	}

	[TestMethod]
	public async Task LeavesStatsWhoseOldValueIsOutsideTheLimits() {
		await Steam.Commit(new() { [First] = true }, new() { [Level] = 5 });

		Assert.AreEqual(RevertState.Refused, StateOf(Level));
		Assert.IsTrue((await Steam.Revert()).Success);
		Assert.AreEqual(5, Steam.ValueOf(Level));
	}

	[TestMethod]
	public async Task CanBeTriedAgainWhenSteamRefuses() {
		await Steam.Commit(new() { [First] = true });
		Steam.Refusal = "Steam rejected the write: Busy.";
		Assert.AreEqual(Steam.Refusal, (await Steam.Revert()).Message);

		Steam.Refusal = null;
		Assert.IsTrue((await Steam.Revert()).Success);
		Assert.IsFalse(Steam.IsUnlocked(First));
	}

	[TestMethod]
	public async Task OnlyTheLatestCommitReverts() {
		await Steam.Commit(new() { [First] = true });
		string older = Steam.Offer()!.Commit.Id;
		await Steam.Commit(new() { [Second] = true });

		// As pressed in a tab still showing the first commit
		Assert.IsFalse((await Steam.Revert(AppID, older)).Success);
		Assert.IsTrue(Steam.IsUnlocked(Second));

		Assert.IsTrue((await Steam.Revert()).Success);
		Assert.IsTrue(Steam.IsUnlocked(First));
		Assert.IsFalse(Steam.IsUnlocked(Second));
	}

	[TestMethod]
	public async Task ACommitThatFinishesFirstWins() {
		await Steam.Commit(new() { [First] = true });
		string older = Steam.Offer()!.Commit.Id;

		// Revert is pressed while the second commit is still talking to Steam, so it waits its turn
		Task<WriteResult>? revert = null;
		Steam.AfterRead = () => revert = Steam.Revert(AppID, older);
		await Steam.Commit(new() { [Second] = true });

		Assert.IsFalse((await revert!).Success);
		Assert.IsTrue(Steam.IsUnlocked(First));
		Assert.AreEqual(Second, Steam.Offer()!.Steps.Single().Change.Id);
	}

	[TestMethod]
	public async Task RemembersOnlyWhatWasSent() {
		await Steam.Commit(new() { [First] = true, [Guarded] = true, ["ACH_UNKNOWN"] = true }, new() { [Cogs] = 5, [Launch] = 9 });

		CollectionAssert.AreEquivalent(new[] { First, Cogs }, Steam.Offer()!.Steps.Select(static step => step.Change.Id).ToArray());
	}

	[TestMethod]
	public async Task CommitsThatStoreNothingKeepTheLastOne() {
		await Steam.Commit(new() { [First] = true });
		string id = Steam.Offer()!.Commit.Id;

		await Steam.Commit(new() { [First] = true });
		Steam.Refusal = "Timed out.";
		await Steam.Commit(new() { [Second] = true });

		Assert.AreEqual(id, Steam.Offer()!.Commit.Id);
	}

	[TestMethod]
	public async Task CommandsAndSchedulesArentOffered() {
		await Steam.SetAchievements(AppID, static achievement => achievement.Definition.ApiName == First, true);
		await Steam.Apply(AppID, new Dictionary<string, bool> { [Second] = true }, null);

		Assert.IsTrue(Steam.IsUnlocked(First));
		Assert.IsNull(Steam.Offer());
	}

	[TestMethod]
	public async Task ResettingClearsIt() {
		Steam.Play(Cogs, 5);
		await Steam.Commit(new() { [First] = true }, new() { [Cogs] = 9 });

		await Steam.Reset(AppID, false);

		Assert.IsTrue(Steam.IsUnlocked(First));
		Assert.IsNull(Steam.Offer());
	}
}
