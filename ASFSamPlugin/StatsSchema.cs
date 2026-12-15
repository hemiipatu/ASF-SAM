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
internal sealed record AchievementDefinition(string ApiName, string DisplayName, string Description, string Icon, string IconGray, uint StatId, int Bit, int Permission, bool Hidden, int GroupId = AchievementSet.BaseGameId, bool Archived = false) {
	/// <summary>Same rule as SAM: permission bits 1|2 mean the achievement is protected (set by game server / official only).</summary>
	internal bool IsProtected => (Permission & 3) != 0;
}

/// <summary>
/// One of Steam's achievement sets: the base game, or a group of achievements that belongs to a DLC. The Steam library shows each set under its own heading, base game first.
/// In the schema: "groups" { "&lt;id&gt;" { "name" {...} "dlcappid" "&lt;appid&gt;" "order" "&lt;n&gt;" "archived" "1" } } beside "stats", and a "groupid" on each achievement bit.
/// No groupid, or one missing from "groups", means the base game. Games without sets have no "groups" node.
/// </summary>
internal sealed record AchievementSet(int Id, string Name, uint DlcAppId, int Order, bool Archived) {
	internal const int BaseGameId = 0;

	internal bool IsDlc => DlcAppId != 0;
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

/// <summary>Sets is empty when the game has none; otherwise in display order with the base game first.</summary>
internal sealed record ParsedSchema(List<AchievementDefinition> Achievements, List<StatDefinition> Stats, List<AchievementSet> Sets) {
	/// <summary>The set an achievement's groupid points at: the base game when it names no known set.</summary>
	internal AchievementSet? SetOf(AchievementDefinition definition) {
		ArgumentNullException.ThrowIfNull(definition);

		if (Sets.Count == 0) {
			return null;
		}

		// A loop rather than List.Find, which ASF's trimmed build drops
		foreach (AchievementSet set in Sets) {
			if (set.Id == definition.GroupId) {
				return set;
			}
		}

		return Sets[0];
	}

	/// <summary>
	/// Steam won't unlock an archived achievement, one in an archived set, or one in a DLC set the account can't play, and rejects the whole store that asks for one.
	/// ownsApp answers null when ownership is unknown; that counts as owned, so Steam decides.
	/// </summary>
	internal bool CanUnlock(AchievementDefinition definition, Func<uint, bool?> ownsApp) {
		ArgumentNullException.ThrowIfNull(definition);
		ArgumentNullException.ThrowIfNull(ownsApp);

		if (definition.Archived) {
			return false;
		}

		AchievementSet? set = SetOf(definition);

		if (set == null) {
			return true;
		}

		if (set.Archived) {
			return false;
		}

		return !set.IsDlc || (ownsApp(set.DlcAppId) ?? true);
	}
}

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

		KeyValue? app = FindAppNode(root, appID);

		if (app == null) {
			return null;
		}

		KeyValue stats = app["stats"];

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
							display["hidden"].AsBoolean(),
							ReadInt(bit["groupid"]),
							ReadInt(bit["archived"]) != 0
						)
					);
				}
			}
		}

		return new ParsedSchema(result, statDefinitions, ParseSets(app["groups"]));
	}

	/// <summary>The sets in display order (Steam's "order", then id), base game first; empty when the schema has no "groups".</summary>
	internal static List<AchievementSet> ParseSets(KeyValue groups) {
		ArgumentNullException.ThrowIfNull(groups);

		List<AchievementSet> sets = new();

		foreach (KeyValue group in groups.Children) {
			if (!int.TryParse(group.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) || (id == AchievementSet.BaseGameId) || sets.Exists(set => set.Id == id)) {
				continue;
			}

			int dlcAppID = ReadInt(group["dlcappid"]);

			sets.Add(
				new AchievementSet(
					id,
					GetLocalized(group["name"], $"Set {id.ToString(CultureInfo.InvariantCulture)}"),
					dlcAppID > 0 ? (uint) dlcAppID : 0,
					ReadInt(group["order"], int.MaxValue),
					ReadInt(group["archived"]) != 0
				)
			);
		}

		if (sets.Count == 0) {
			return sets;
		}

		sets.Sort(static (left, right) => left.Order != right.Order ? left.Order.CompareTo(right.Order) : left.Id.CompareTo(right.Id));
		sets.Insert(0, new AchievementSet(AchievementSet.BaseGameId, "Base game", 0, int.MinValue, false));

		return sets;
	}

	/// <summary>The node holding "stats" (and "groups" beside it).</summary>
	private static KeyValue? FindAppNode(KeyValue root, uint appID) {
		// SK2's binary reader may leave the appid node as the root itself, or as its child, depending on version - accept both
		if (root["stats"].Children.Count > 0) {
			return root;
		}

		KeyValue appNode = root[appID.ToString(CultureInfo.InvariantCulture)];

		if (appNode["stats"].Children.Count > 0) {
			return appNode;
		}

		foreach (KeyValue child in root.Children) {
			if (child["stats"].Children.Count > 0) {
				return child;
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
