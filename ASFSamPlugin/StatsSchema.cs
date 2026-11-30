using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using SteamKit2;

namespace ASFSamPlugin;

/// <summary>One achievement from the game's stats schema. Achievements are single bits inside a "bits" stat.</summary>
internal sealed record AchievementDefinition(string ApiName, string DisplayName, uint StatId, int Bit, int Permission, bool Hidden) {
	/// <summary>Same rule as SAM: permission bits 1|2 mean the achievement is protected (set by game server / official only).</summary>
	internal bool IsProtected => (Permission & 3) != 0;
}

/// <summary>Port of SAM.Game Manager.LoadUserGameStatsSchema, reading the binary KeyValues schema Steam returns in CMsgClientGetUserStatsResponse.schema (same format as UserGameStatsSchema_&lt;appid&gt;.bin).</summary>
internal static class StatsSchema {
	// SAM's APITypes.UserStatType
	private const int TypeAchievements = 4;
	private const int TypeGroupAchievements = 5;

	internal static List<AchievementDefinition>? ParseAchievements(byte[] schema, uint appID) {
		ArgumentNullException.ThrowIfNull(schema);

		if (schema.Length == 0) {
			return null;
		}

		KeyValue root = new();

		using (MemoryStream stream = new(schema, false)) {
			if (!root.TryReadAsBinary(stream)) {
				return null;
			}
		}

		KeyValue? stats = FindStatsNode(root, appID);

		if (stats == null) {
			return null;
		}

		List<AchievementDefinition> result = [];

		foreach (KeyValue stat in stats.Children) {
			int type = ParseType(stat);

			if (type is not (TypeAchievements or TypeGroupAchievements)) {
				continue;
			}

			// The stat's key is its numeric stat ID; fall back to an "id" child if present
			if (!uint.TryParse(stat.Name, NumberStyles.None, CultureInfo.InvariantCulture, out uint statID)) {
				statID = stat["id"].AsUnsignedInteger();

				if (statID == 0) {
					continue;
				}
			}

			int statPermission = stat["permission"].AsInteger();

			foreach (KeyValue bits in stat.Children) {
				if (!string.Equals(bits.Name, "bits", StringComparison.OrdinalIgnoreCase)) {
					continue;
				}

				foreach (KeyValue bit in bits.Children) {
					if (!int.TryParse(bit.Name, NumberStyles.None, CultureInfo.InvariantCulture, out int bitIndex)) {
						bitIndex = bit["bit"].AsInteger(-1);
					}

					if (bitIndex is < 0 or > 31) {
						continue;
					}

					string apiName = bit["name"].AsString() ?? "";

					if (apiName.Length == 0) {
						continue;
					}

					KeyValue display = bit["display"];

					result.Add(
						new AchievementDefinition(
							apiName,
							GetLocalized(display["name"], apiName),
							statID,
							bitIndex,
							bit["permission"].AsInteger() | statPermission,
							display["hidden"].AsBoolean()
						)
					);
				}
			}
		}

		return result;
	}

	private static KeyValue? FindStatsNode(KeyValue root, uint appID) {
		// SK2's binary reader may leave the appid node as the root itself, or as its child, depending on version - accept both
		if (root["stats"].Children.Count > 0) {
			return root["stats"];
		}

		KeyValue appNode = root[appID.ToString(CultureInfo.InvariantCulture)];

		if (appNode["stats"].Children.Count > 0) {
			return appNode["stats"];
		}

		foreach (KeyValue child in root.Children) {
			if (child["stats"].Children.Count > 0) {
				return child["stats"];
			}
		}

		return null;
	}

	private static int ParseType(KeyValue stat) {
		KeyValue typeNode = stat["type"];

		if (typeNode.Value != null) {
			if (int.TryParse(typeNode.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int numeric)) {
				return numeric;
			}

			// New-format schema uses names
			switch (typeNode.Value.ToUpperInvariant()) {
				case "ACHIEVEMENTS":
					return TypeAchievements;
				case "GROUPACHIEVEMENTS":
				case "GROUP_ACHIEVEMENTS":
					return TypeGroupAchievements;
			}
		}

		return stat["type_int"].AsInteger();
	}

	private static string GetLocalized(KeyValue node, string fallback) {
		if (node == KeyValue.Invalid) {
			return fallback;
		}

		if (!string.IsNullOrEmpty(node.Value)) {
			return node.Value;
		}

		string? english = node["english"].Value;

		if (!string.IsNullOrEmpty(english)) {
			return english;
		}

		foreach (KeyValue child in node.Children) {
			if (!string.IsNullOrEmpty(child.Value) && !string.Equals(child.Name, "token", StringComparison.OrdinalIgnoreCase)) {
				return child.Value;
			}
		}

		return fallback;
	}
}
