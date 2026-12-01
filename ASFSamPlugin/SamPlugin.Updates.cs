using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ArchiSteamFarm.Core;
using ArchiSteamFarm.Plugins.Interfaces;
using ArchiSteamFarm.Storage;
using ArchiSteamFarm.Web.GitHub;
using ArchiSteamFarm.Web.GitHub.Data;

namespace ASFSamPlugin;

/// <summary>
///     Lets ASF update the plugin from this repository's GitHub releases, automatically or with the "updateplugins" command.
/// </summary>
internal sealed partial class SamPlugin {
	// ASF's own folder name for the previous files during an update (SharedInfo.UpdateDirectoryOld is internal)
	private const string UpdateBackupDirectory = "_old";

	private const string SchedulesDirectory = "schedules";

	public string RepositoryName => "hemiipatu/ASF-SAM";

	/// <summary>
	///     Releases are tagged v&lt;version&gt; and a "latest" alias also exists, while ASF's default implementation expects
	///     the tag to be a bare version. So pick the newest v&lt;version&gt; release ourselves.
	/// </summary>
	async Task<Uri?> IPluginUpdates.GetTargetReleaseURL(Version asfVersion, string asfVariant, bool asfUpdate, GlobalConfig.EUpdateChannel updateChannel, bool forced) {
		ArgumentNullException.ThrowIfNull(asfVersion);
		ArgumentException.ThrowIfNullOrEmpty(asfVariant);

		bool stable = updateChannel != GlobalConfig.EUpdateChannel.PreRelease;

		ImmutableList<ReleaseResponse>? releases = await GitHubService.GetReleases(RepositoryName, 20).ConfigureAwait(false);

		if (releases == null) {
			ASF.ArchiLogger.LogGenericWarning($"{Name}: couldn't read the releases of {RepositoryName}");

			return null;
		}

		(ReleaseResponse Release, Version Version)? newest = null;

		foreach (ReleaseResponse release in releases) {
			if ((stable && release.IsPreRelease) || !TryParseReleaseTag(release.Tag, out Version? releaseVersion)) {
				continue;
			}

			if ((newest == null) || (releaseVersion > newest.Value.Version)) {
				newest = (release, releaseVersion);
			}
		}

		if (newest == null) {
			ASF.ArchiLogger.LogGenericWarning($"{Name}: no v<version> release found in {RepositoryName}");

			return null;
		}

		(ReleaseResponse target, Version newVersion) = newest.Value;

		if (!forced && (Version >= newVersion)) {
			ASF.ArchiLogger.LogGenericInfo($"{Name}: {Version} is up to date (latest release is {newVersion})");

			return null;
		}

		ReleaseAsset? asset = FindReleaseAsset(newVersion, target.Assets);

		if (asset == null) {
			ASF.ArchiLogger.LogGenericWarning($"{Name}: release {target.Tag} has no ASFSamPlugin-{newVersion}.zip");

			return null;
		}

		ASF.ArchiLogger.LogGenericInfo($"{Name}: updating from {Version} to {newVersion}");

		return asset.DownloadURL;
	}

	/// <summary>
	///     ASF moves everything in the plugin folder to "_old" before copying the new files in, and deletes "_old" at the next
	///     start. Schedules live in the plugin folder, so copy them back before ASF restarts.
	/// </summary>
	public Task OnPluginUpdateFinished() {
		string? pluginDirectory = Path.GetDirectoryName(typeof(SamPlugin).Assembly.Location);

		if (string.IsNullOrEmpty(pluginDirectory)) {
			return Task.CompletedTask;
		}

		string oldSchedules = Path.Combine(pluginDirectory, UpdateBackupDirectory, SchedulesDirectory);

		if (!Directory.Exists(oldSchedules)) {
			return Task.CompletedTask;
		}

		string schedules = Path.Combine(pluginDirectory, SchedulesDirectory);

		try {
			Directory.CreateDirectory(schedules);

			foreach (string file in Directory.GetFiles(oldSchedules, "*")) {
				string target = Path.Combine(schedules, Path.GetFileName(file));

				// A file already there was written by the running scheduler after the move, so it's the newer one
				if (!File.Exists(target)) {
					File.Copy(file, target);
				}
			}
		} catch (Exception e) {
			ASF.ArchiLogger.LogGenericWarning($"{Name}: couldn't restore schedules from {oldSchedules}: {e.Message}");
		}

		return Task.CompletedTask;
	}

	private static ReleaseAsset? FindReleaseAsset(Version newVersion, IReadOnlyCollection<ReleaseAsset> assets) {
		string expected = $"{nameof(ASFSamPlugin)}-{newVersion}.zip";

		ReleaseAsset? exact = assets.FirstOrDefault(asset => asset.Name.Equals(expected, StringComparison.OrdinalIgnoreCase));

		if (exact != null) {
			return exact;
		}

		// Fall back to the only zip in the release, like ASF does
		List<ReleaseAsset> zips = assets.Where(static asset => asset.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)).ToList();

		return zips.Count == 1 ? zips[0] : null;
	}

	private static bool TryParseReleaseTag(string tag, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Version? version) {
		version = null;

		if (string.IsNullOrEmpty(tag) || ((tag[0] != 'v') && (tag[0] != 'V'))) {
			return false;
		}

		return Version.TryParse(tag.AsSpan(1), out version);
	}
}
