using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static ASFSamPlugin.Tests.FakeSteam;

namespace ASFSamPlugin.Tests;

/// <summary>What the plugin sends to Steam, and what it holds back.</summary>
[TestClass]
public sealed class CommitTests {
	private readonly FakeSteam Steam = new();

	[TestMethod]
	public async Task OneRefusedChangeDoesntStopTheRest() {
		Steam.OwnsDlc = false;

		WriteResult result = await Steam.Commit(new() { [First] = true, [Dlc] = true, [Guarded] = true });

		Assert.IsFalse(result.Success, "the page must say something was skipped");
		StringAssert.Contains(result.Message, Dlc);
		StringAssert.Contains(result.Message, Guarded);
		Assert.IsTrue(Steam.IsUnlocked(First));
		Assert.IsFalse(Steam.IsUnlocked(Dlc));
		Assert.IsFalse(Steam.IsUnlocked(Guarded));
	}

	[TestMethod]
	public async Task OtherAchievementsInTheBlockKeepTheirState() {
		Steam.Play(Second, true);
		Steam.Play(Guarded, true);

		await Steam.Commit(new() { [First] = true });

		Assert.IsTrue(Steam.IsUnlocked(Second));
		Assert.IsTrue(Steam.IsUnlocked(Guarded));
	}

	[TestMethod]
	[DataRow(Cogs, 51.0)]
	[DataRow(Cogs, -1.0)]
	[DataRow(Cogs, 1.5)]
	[DataRow(Runs, 127.0)]
	[DataRow(Launch, 1.0)]
	[DataRow(Distance, double.NaN)]
	public async Task StatsOutsideTheRulesArentSent(string name, double value) {
		Steam.Play(Runs, 128);
		double before = Steam.ValueOf(name);

		Assert.IsFalse((await Steam.Commit(stats: new() { [name] = value })).Success);
		Assert.AreEqual(before, Steam.ValueOf(name));
		Assert.AreEqual(0, Steam.Writes);
	}

	[TestMethod]
	public async Task NothingToChangeSendsNothing() {
		Steam.Play(First, true);

		Assert.IsTrue((await Steam.Commit(new() { [First] = true }, new() { [Cogs] = 0 })).Success);
		Assert.AreEqual(0, Steam.Writes);
	}

	[TestMethod]
	public async Task ResettingKeepsWhatIsProtected() {
		Steam.Play(First, true);
		Steam.Play(Guarded, true);
		Steam.Play(Cogs, 9);
		Steam.Play(Launch, 4);

		Assert.IsTrue((await Steam.Reset(AppID, true)).Success);

		Assert.IsFalse(Steam.IsUnlocked(First));
		Assert.IsTrue(Steam.IsUnlocked(Guarded));
		Assert.AreEqual(0, Steam.ValueOf(Cogs));
		Assert.AreEqual(4, Steam.ValueOf(Launch));
	}
}
