// Ported from Steam Achievement Manager (SAM.Game/Manager.cs, LoadUserGameStatsSchema),
// Copyright (c) 2024 Rick (gibbed), zlib License. Altered: rewritten for ArchiSteamFarm.
// See THIRD-PARTY-NOTICES.md.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using SteamKit2;

namespace ASFSamPlugin;

/// <summary>One achievement from the game's stats schema. Achievements are single bits inside a "bits" stat.</summary>
internal sealed record AchievementDefinition(string ApiName, string DisplayName, string Description, string Icon, string IconGray, uint StatId, int Bit, int Permission, bool Hidden) {
	/// <summary>Same rule as SAM: permission bits 1|2 mean the achievement is protected (set by game server / official only).</summary>
	internal bool IsProtected => (Permission & 3) != 0;
}

internal enum StatKind : byte {
	Integer = 1,
	Float = 2,
	AverageRate = 3
}

/// <summary>One integer/float stat from the schema. Values travel as raw 32-bit words: ints as two's complement, floats as IEEE bits.</summary>
internal sealed record StatDefinition(string Name, string DisplayName, uint StatId, StatKind Kind, double MinValue, double MaxValue, double DefaultValue, double MaxChange, bool IncrementOnly, int Permission) {
	internal bool IsProtected => (Permission & 3) != 0;

	internal bool IsInteger => Kind == StatKind.Integer;

	internal double Decode(uint raw) => IsInteger ? unchecked((int) raw) : BitConverter.UInt32BitsToSingle(raw);

	internal uint Encode(double value) => IsInteger ? unchecked((uint) (int) value) : BitConverter.SingleToUInt32Bits((float) value);
}

internal sealed record ParsedSchema(List<AchievementDefinition> Achievements, List<StatDefinition> Stats);

/// <summary>Port of SAM.Game Manager.LoadUserGameStatsSchema, reading the binary KeyValues schema Steam returns in CMsgClientGetUserStatsResponse.schema (same format as UserGameStatsSchema_&lt;appid&gt;.bin).</summary>
internal static class StatsSchema {
	// SAM's APITypes.UserStatType
	private const int TypeAchievements = 4;
	private const int TypeGroupAchievements = 5;

	internal static ParsedSchema? Parse(byte[] schema, uint appID) {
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

		List<AchievementDefinition> result = new();
		List<StatDefinition> statDefinitions = new();

		foreach (KeyValue stat in stats.Children) {
			int type = ParseType(stat);

			// The stat's key is its numeric stat ID; fall back to an "id" child if present
			if (!uint.TryParse(stat.Name, NumberStyles.None, CultureInfo.InvariantCulture, out uint statID)) {
				statID = stat["id"].AsUnsignedInteger();

				if (statID == 0) {
					continue;
				}
			}

			int statPermission = ReadInt(stat["permission"]);

			if (type is (int) StatKind.Integer or (int) StatKind.Float or (int) StatKind.AverageRate) {
				string name = stat["name"].AsString() ?? "";

				if (name.Length == 0) {
					continue;
				}

				bool isInteger = type == (int) StatKind.Integer;

				statDefinitions.Add(
					new StatDefinition(
						name,
						GetLocalized(stat["display"]["name"], name),
						statID,
						(StatKind) type,
						isInteger ? ReadInt(stat["min"], int.MinValue) : ReadFloat(stat["min"], float.MinValue),
						isInteger ? ReadInt(stat["max"], int.MaxValue) : ReadFloat(stat["max"], float.MaxValue),
						isInteger ? ReadInt(stat["default"]) : ReadFloat(stat["default"]),
						isInteger ? ReadInt(stat["maxchange"]) : ReadFloat(stat["maxchange"]),
						stat["incrementonly"].AsBoolean(),
						statPermission
					)
				);

				continue;
			}

			if (type is not (TypeAchievements or TypeGroupAchievements)) {
				continue;
			}

			foreach (KeyValue bits in stat.Children) {
				if (!string.Equals(bits.Name, "bits", StringComparison.OrdinalIgnoreCase)) {
					continue;
				}

				foreach (KeyValue bit in bits.Children) {
					if (!int.TryParse(bit.Name, NumberStyles.None, CultureInfo.InvariantCulture, out int bitIndex)) {
						bitIndex = ReadInt(bit["bit"], -1);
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
							GetLocalized(display["desc"], ""),
							display["icon"].AsString() ?? "",
							display["icon_gray"].AsString() ?? "",
							statID,
							bitIndex,
							ReadInt(bit["permission"]) | statPermission,
							display["hidden"].AsBoolean()
						)
					);
				}
			}
		}

		return new ParsedSchema(result, statDefinitions);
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

		return ReadInt(stat["type_int"]);
	}

	// KeyValue.AsInteger and AsFloat are dropped from ASF 7's trimmed SteamKit2, so parse the value the same way here.
	private static int ReadInt(KeyValue node, int fallback = 0) => int.TryParse(node.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : fallback;

	private static float ReadFloat(KeyValue node, float fallback = 0) => float.TryParse(node.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) ? value : fallback;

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
