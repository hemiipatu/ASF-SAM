// Ported from Steam Achievement Manager (SAM.Game/ScheduleTiming.cs and ScheduleDialog.cs; gibbed's SAM and
// hemiipatu's fork), Copyright (c) 2024 Rick (gibbed), zlib License. Altered: rewritten for ArchiSteamFarm.
// See THIRD-PARTY-NOTICES.md.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ArchiSteamFarm.Core;
using ArchiSteamFarm.Web.Responses;

namespace ASFSamPlugin.Scheduling;

internal sealed record SourcePlayer(ulong SteamID, string Name);

/// <summary>Builds a schedule from another player's unlock times. Port of SAM.Game ScheduleDialog.ResolveProfile / OnUserStatsReceived.</summary>
internal static class ScheduleBuilder {
	internal static bool IsSteamID(ulong id) => ((id >> 32) == 0x01100001) && ((uint) id != 0);

	/// <summary>Accepts https://steamcommunity.com/(id|profiles)/x or https://steamhunters.com/(id|profiles)/x (any trailing path).</summary>
	internal static async Task<(SourcePlayer? Player, string? Error)> ResolveProfile(string text, CancellationToken cancellationToken) {
		if (!Uri.TryCreate((text ?? "").Trim(), UriKind.Absolute, out Uri? uri) || (uri.Scheme != Uri.UriSchemeHttps) || !uri.IsDefaultPort || !string.IsNullOrEmpty(uri.UserInfo) ||
			!(string.Equals(uri.Host, "steamcommunity.com", StringComparison.OrdinalIgnoreCase) || string.Equals(uri.Host, "steamhunters.com", StringComparison.OrdinalIgnoreCase))) {
			return (null, "Enter an HTTPS Steam Community or Steam Hunters profile URL.");
		}

		string[] parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);

		if ((parts.Length < 2) || !(string.Equals(parts[0], "id", StringComparison.OrdinalIgnoreCase) || string.Equals(parts[0], "profiles", StringComparison.OrdinalIgnoreCase))) {
			return (null, "The URL must contain /id/ or /profiles/ followed by a player identifier.");
		}

		string identifier = Uri.UnescapeDataString(parts[1]);
		Uri xmlUrl;

		if (ulong.TryParse(identifier, NumberStyles.None, CultureInfo.InvariantCulture, out ulong numericID)) {
			if (!IsSteamID(numericID)) {
				return (null, "The profile does not contain a valid 64-bit Steam ID.");
			}

			xmlUrl = new Uri($"https://steamcommunity.com/profiles/{numericID}/?xml=1");
		} else {
			if (!string.Equals(parts[0], "id", StringComparison.OrdinalIgnoreCase) || (identifier.Length == 0) || !IsVanity(identifier)) {
				return (null, "The profile identifier is invalid.");
			}

			xmlUrl = new Uri("https://steamcommunity.com/id/" + Uri.EscapeDataString(identifier) + "/?xml=1");
		}

		string? xml = await GetText(xmlUrl, cancellationToken).ConfigureAwait(false);
		string? id64 = xml != null ? XmlValue(xml, "steamID64", 0) : null;
		string name = (xml != null ? XmlValue(xml, "steamID", 0) : null) ?? "";

		if ((id64 != null) && ulong.TryParse(id64, NumberStyles.None, CultureInfo.InvariantCulture, out ulong resolved) && IsSteamID(resolved)) {
			return (new SourcePlayer(resolved, name), null);
		}

		// Numeric IDs are usable even if the profile page couldn't be read
		return numericID != 0 ? (new SourcePlayer(numericID, ""), null) : (null, "Steam could not resolve this profile. Use its Steam Community profile URL instead.");
	}

	/// <summary>
	///     Source player's unlocked achievements (apiName -> unlock time). Tries the CM (like SAM's RequestUserStats) and
	///     falls back to the public Steam Community achievements XML.
	/// </summary>
	internal static async Task<(Dictionary<string, uint>? Unlocks, string? Error)> GetSourceUnlocks(UserStatsHandler handler, uint appID, ulong sourceID, CancellationToken cancellationToken) {
		(GameStats? stats, string? error) = await handler.GetStats(appID, cancellationToken, sourceID).ConfigureAwait(false);

		if (stats != null) {
			Dictionary<string, uint> result = new(StringComparer.OrdinalIgnoreCase);

			foreach (AchievementState achievement in stats.Achievements.Where(static achievement => achievement.Unlocked)) {
				result[achievement.Definition.ApiName] = achievement.UnlockedAt.HasValue ? (uint) new DateTimeOffset(achievement.UnlockedAt.Value, TimeSpan.Zero).ToUnixTimeSeconds() : 0;
			}

			return (result, null);
		}

		string? xml = await GetText(new Uri($"https://steamcommunity.com/profiles/{sourceID}/stats/{appID}/achievements/?xml=1"), cancellationToken).ConfigureAwait(false);

		if (xml == null) {
			return (null, $"Steam refused the player's stats ({error}) and the community page couldn't be read. Is the profile and game details page public?");
		}

		Dictionary<string, uint> fromXml = new(StringComparer.OrdinalIgnoreCase);
		int index = 0;

		while ((index = xml.IndexOf("<achievement ", index, StringComparison.Ordinal)) >= 0) {
			int end = xml.IndexOf("</achievement>", index, StringComparison.Ordinal);

			if (end < 0) {
				break;
			}

			string block = xml.Substring(index, end - index);
			index = end;

			if (!block.Contains("closed=\"1\"", StringComparison.Ordinal)) {
				continue;
			}

			string? apiName = XmlValue(block, "apiname", 0);

			if (string.IsNullOrEmpty(apiName)) {
				continue;
			}

			uint.TryParse(XmlValue(block, "unlockTimestamp", 0), NumberStyles.None, CultureInfo.InvariantCulture, out uint time);
			fromXml[apiName] = time;
		}

		return fromXml.Count > 0 || xml.Contains("<achievements>", StringComparison.Ordinal)
			? (fromXml, null)
			: (null, $"Steam refused the player's stats ({error}) and their achievements page is private or unavailable.");
	}

	/// <summary>Same eligibility rules as SAM: source must have it with a time; skip ones the bot already has, protected ones, and ones Steam won't unlock for the bot (DLC not owned, or archived).</summary>
	internal static AchievementSchedule Build(GameStats own, Dictionary<string, uint> sourceUnlocks, SourcePlayer source, string botName, string gameName) {
		List<ScheduledAchievement> items = new();
		List<ExcludedAchievement> excluded = new();

		foreach (AchievementState achievement in own.Achievements) {
			AchievementDefinition definition = achievement.Definition;

			if (!sourceUnlocks.TryGetValue(definition.ApiName, out uint time)) {
				continue;
			}

			string reason = achievement.Unlocked ? "already-unlocked" : definition.IsProtected ? "protected" : !achievement.CanUnlock ? "unavailable" : time == 0 ? "missing-time" : "";

			if (reason.Length > 0) {
				excluded.Add(new ExcludedAchievement { Id = definition.ApiName, Name = definition.DisplayName, Reason = reason });

				continue;
			}

			items.Add(new ScheduledAchievement { Id = definition.ApiName, Name = definition.DisplayName, SourceTime = time });
		}

		return new AchievementSchedule {
			AppID = own.AppID,
			BotName = botName,
			GameName = gameName,
			SourceID = source.SteamID,
			SourceName = source.Name,
			Items = ScheduleTiming.Order(items),
			Excluded = excluded,
			CreatedUtc = DateTime.UtcNow
		};
	}

	private static bool IsVanity(string identifier) {
		foreach (char c in identifier) {
			if (!char.IsLetterOrDigit(c) && (c != '_') && (c != '-')) {
				return false;
			}
		}

		return true;
	}

	private static async Task<string?> GetText(Uri url, CancellationToken cancellationToken) {
		if (ASF.WebBrowser == null) {
			return null;
		}

		BinaryResponse? response = await ASF.WebBrowser.UrlGetToBinary(url, cancellationToken: cancellationToken).ConfigureAwait(false);

		if (response?.Content is not { Count: > 0 } content) {
			return null;
		}

		byte[] bytes = content as byte[] ?? new List<byte>(content).ToArray();

		return Encoding.UTF8.GetString(bytes);
	}

	/// <summary>Minimal XML text extraction (System.Xml is trimmed out of ASF's OS builds). Handles CDATA.</summary>
	private static string? XmlValue(string xml, string tag, int start) {
		string open = "<" + tag + ">";
		int begin = xml.IndexOf(open, start, StringComparison.Ordinal);

		if (begin < 0) {
			return null;
		}

		begin += open.Length;
		int end = xml.IndexOf("</" + tag + ">", begin, StringComparison.Ordinal);

		if (end < 0) {
			return null;
		}

		string value = xml.Substring(begin, end - begin).Trim();

		if (value.StartsWith("<![CDATA[", StringComparison.Ordinal) && value.EndsWith("]]>", StringComparison.Ordinal)) {
			value = value.Substring(9, value.Length - 12);
		}

		return value.Trim();
	}
}
