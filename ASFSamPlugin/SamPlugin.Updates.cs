using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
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
	///     Releases are tagged v&lt;version&gt; (older ones also had a "latest" alias, which is skipped), while ASF's default
	///     implementation expects the tag to be a bare version. So pick the release ourselves: the newest v&lt;version&gt; release that has a zip built
	///     for the ASF version being run (or being updated to), since ASF's trimmed build only loads a plugin built for it.
	/// </summary>
	async Task<Uri?> IPluginUpdates.GetTargetReleaseURL(Version asfVersion, string asfVariant, bool asfUpdate, EUpdateChannel updateChannel, bool forced, CancellationToken cancellationToken) {
		ArgumentNullException.ThrowIfNull(asfVersion);
		ArgumentException.ThrowIfNullOrEmpty(asfVariant);

		bool stable = updateChannel != EUpdateChannel.PreRelease;

		ImmutableList<ReleaseResponse>? releases = await GitHubService.GetReleases(RepositoryName, 20, cancellationToken).ConfigureAwait(false);

		if (releases == null) {
			ASF.ArchiLogger.LogGenericWarning($"{Name}: couldn't read the releases of {RepositoryName}");

			return null;
		}

		List<(ReleaseResponse Release, Version Version)> candidates = [];

		foreach (ReleaseResponse release in releases) {
			if ((stable && release.IsPreRelease) || !TryParseReleaseTag(release.Tag, out Version? releaseVersion)) {
				continue;
			}

			candidates.Add((release, releaseVersion));
		}

		if (candidates.Count == 0) {
			ASF.ArchiLogger.LogGenericWarning($"{Name}: no v<version> release found in {RepositoryName}");

			return null;
		}

		candidates.Sort(static (left, right) => right.Version.CompareTo(left.Version));

		Version newest = candidates[0].Version;

		foreach ((ReleaseResponse release, Version releaseVersion) in candidates) {
			ReleaseAsset? asset = FindReleaseAsset(releaseVersion, asfVersion, release.Assets);

			if (asset == null) {
				continue;
			}

			if (releaseVersion < newest) {
				ASF.ArchiLogger.LogGenericWarning($"{Name}: release {newest} isn't built for ASF {asfVersion}, using {releaseVersion} instead");
			}

			if (!forced && (Version >= releaseVersion)) {
				ASF.ArchiLogger.LogGenericInfo($"{Name}: {Version} is up to date for ASF {asfVersion}");

				return null;
			}

			ASF.ArchiLogger.LogGenericInfo($"{Name}: updating from {Version} to {releaseVersion} (built for ASF {asfVersion})");

			return asset.DownloadURL;
		}

		// Nothing to install for this ASF version; during an ASF update this means the plugin won't load after it
		ASF.ArchiLogger.LogGenericWarning(
			asfUpdate
				? $"{Name}: no release is built for ASF {asfVersion} yet, so {Name} {Version} stays installed and won't load until a matching release is out"
				: $"{Name}: no release is built for ASF {asfVersion}, keeping {Version}"
		);

		return null;
	}

	/// <summary>
	///     ASF moves everything in the plugin folder to "_old" before copying the new files in, and deletes "_old" at the next
	///     start. Schedules live in the plugin folder, so copy them back before ASF restarts.
	/// </summary>
	public Task OnPluginUpdateFinished(CancellationToken cancellationToken = default) {
		string? pluginDirectory = Path.GetDirectoryName(typeof(SamPlugin).Assembly.Location);

		if (string.IsNullOrEmpty(pluginDirectory)) {
			return Task.CompletedTask;
		}

		string oldSchedules = Path.Join(pluginDirectory, UpdateBackupDirectory, SchedulesDirectory);

		if (!Directory.Exists(oldSchedules)) {
			return Task.CompletedTask;
		}

		string schedules = Path.Join(pluginDirectory, SchedulesDirectory);

		try {
			Directory.CreateDirectory(schedules);

			foreach (string file in Directory.GetFiles(oldSchedules, "*")) {
				string target = Path.Join(schedules, Path.GetFileName(file));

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

	// Release zips are named ASFSamPlugin-<version>-ASF-<asfVersion>.zip by tools/package.sh; older ones without the ASF
	// version can't be checked, so they are never picked
	private static ReleaseAsset? FindReleaseAsset(Version releaseVersion, Version asfVersion, IReadOnlyCollection<ReleaseAsset> assets) {
		string expected = $"{nameof(ASFSamPlugin)}-{releaseVersion}-ASF-{asfVersion}.zip";

		return assets.FirstOrDefault(asset => asset.Name.Equals(expected, StringComparison.OrdinalIgnoreCase));
	}

	private static bool TryParseReleaseTag(string tag, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Version? version) {
		version = null;

		if (string.IsNullOrEmpty(tag) || ((tag[0] != 'v') && (tag[0] != 'V'))) {
			return false;
		}

		// The string overload: ASF's trimmed build drops the span one
		return Version.TryParse(tag[1..], out version);
	}
}
