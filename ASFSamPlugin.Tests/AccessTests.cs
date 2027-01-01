using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using ArchiSteamFarm.Steam;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SteamKit2;

namespace ASFSamPlugin.Tests;

/// <summary>Who gets an answer: to a command, and from Steam.</summary>
[TestClass]
public sealed class AccessTests {
	// Never started: a command that is turned away doesn't touch its bot
	private static readonly Bot Stranger = (Bot) RuntimeHelpers.GetUninitializedObject(typeof(Bot));

	[TestMethod]
	[DataRow("samhelp", EBotUserAccess.None)]
	[DataRow("samschedule", EBotUserAccess.None)]
	[DataRow("samschedule", EBotUserAccess.Operator)]
	[DataRow("samlist", EBotUserAccess.None)]
	[DataRow("samlist game", EBotUserAccess.Operator)]
	[DataRow("samunlock 480", EBotUserAccess.Operator)]
	[DataRow("samlock nothing all", EBotUserAccess.None)]
	public async Task WithoutAccessThereIsNoAnswer(string command, EBotUserAccess access) =>
		Assert.IsNull(await new SamPlugin().OnBotCommand(Stranger, access, command, command.Split(' ')));

	[TestMethod]
	public void ALateAnswerDoesntReachANewerRequest() {
		ConcurrentDictionary<ulong, (ulong GameID, TaskCompletionSource<string> Tcs)> pending = new();
		TaskCompletionSource<string> own = new();
		pending[2] = (480, own);

		// Request 1, for another player's stats of the same game, had timed out
		UserStatsHandler.Complete(pending, new JobID(1), 480, "theirs");
		Assert.IsFalse(own.Task.IsCompleted);

		UserStatsHandler.Complete(pending, new JobID(2), 480, "own");
		Assert.AreEqual("own", own.Task.Result);
		Assert.IsEmpty(pending);
	}
}
