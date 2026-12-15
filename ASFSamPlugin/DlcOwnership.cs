using ArchiSteamFarm.Core;
using ArchiSteamFarm.Steam;
using ArchiSteamFarm.Storage;

namespace ASFSamPlugin;

/// <summary>Whether a bot's account owns an app (such as a DLC), from its licences and ASF's package database.</summary>
internal static class DlcOwnership {
	/// <summary>True or false when the bot's packages say so; null when a package's contents aren't known yet, so the caller lets Steam decide.</summary>
	internal static bool? Owns(Bot bot, uint appID) {
		if (ASF.GlobalDatabase == null) {
			return null;
		}

		bool unknown = false;

		foreach (uint packageID in bot.OwnedPackages.Keys) {
			if (!ASF.GlobalDatabase.PackagesDataReadOnly.TryGetValue(packageID, out PackageData? package)) {
				unknown = true;

				continue;
			}

			if (package.AppIDs?.Contains(appID) == true) {
				return true;
			}
		}

		return unknown ? null : false;
	}
}
