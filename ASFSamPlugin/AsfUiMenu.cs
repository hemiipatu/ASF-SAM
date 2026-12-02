using System;
using System.Composition;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using ArchiSteamFarm.Core;
using ArchiSteamFarm.Plugins.Interfaces;

namespace ASFSamPlugin;

/// <summary>
///     Adds a "SAM" entry to ASF-ui's side menu. ASF-ui has no plugin menu hook, so at every start this copies ASF's
///     own www/index.html with one extra script tag into a folder served at "/" (plugin files are served before
///     ASF-ui's). Only index.html is overridden, and it's regenerated from the current ASF-ui on each start, so ASF
///     updates keep working. Delete the plugin's "asf-ui" folder and restart to undo.
/// </summary>
[Export(typeof(IPlugin))]
internal sealed class AsfUiMenu : IWebInterface {
	private const string Marker = "<!-- ASFSamPlugin menu -->";

	private static string? GeneratedDirectory;

	/// <summary>True when ASF-ui is being served with the SAM menu script (so /SAM/ can open inside ASF-ui).</summary>
	internal static bool Integrated => GeneratedDirectory != null;

	[JsonInclude]
	public string Name => "SamPlugin ASF-ui menu";

	[JsonInclude]
	public Version Version => typeof(AsfUiMenu).Assembly.GetName().Version ?? throw new InvalidOperationException(nameof(Version));

	/// <summary>Absolute path of the generated folder; a missing folder simply means no override.</summary>
	public string PhysicalPath => GeneratedDirectory ?? Path.Join(PluginDirectory, "asf-ui");

	[JsonInclude]
	public string WebPath => "/";

	private static string PluginDirectory => Path.GetDirectoryName(typeof(AsfUiMenu).Assembly.Location) ?? "";

	public Task OnLoaded(CancellationToken cancellationToken = default) {
		try {
			Generate();
		} catch (Exception e) {
			ASF.ArchiLogger.LogGenericWarning($"SamPlugin: couldn't add the SAM link to ASF-ui's menu: {e.Message}");
		}

		return Task.CompletedTask;
	}

	private static void Generate() {
		string? source = FindAsfUiIndex();

		if (source == null) {
			ASF.ArchiLogger.LogGenericInfo("SamPlugin: ASF-ui not found, no menu link added.");

			return;
		}

		string html = File.ReadAllText(source);

		if (html.Contains(Marker, StringComparison.Ordinal)) {
			return; // shouldn't happen (we never write into ASF's www), but never inject twice
		}

		string version = typeof(AsfUiMenu).Assembly.GetName().Version?.ToString() ?? "0";
		string tag = $"{Marker}<script src=\"/SAM/asf-ui-menu.js?v={version}\" defer></script>";
		int body = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
		string patched = body >= 0 ? html.Substring(0, body) + tag + html.Substring(body) : html + tag;
		byte[] bytes = Encoding.UTF8.GetBytes(patched);

		string[] candidates = [
			Path.Join(PluginDirectory, "asf-ui"),
			Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ASFSamPlugin", "asf-ui")
		];

		foreach (string directory in candidates) {
			try {
				Directory.CreateDirectory(directory);
				string target = Path.Join(directory, "index.html");
				string temp = target + ".tmp";

				using (FileStream stream = new(temp, FileMode.Create, FileAccess.Write, FileShare.None)) {
					stream.Write(bytes, 0, bytes.Length);
				}

				File.Move(temp, target, true);
				GeneratedDirectory = directory;
				ASF.ArchiLogger.LogGenericInfo($"SamPlugin: added a SAM link to ASF-ui's menu ({target}).");

				return;
			} catch (Exception) {
				// try the next location
			}
		}

		ASF.ArchiLogger.LogGenericWarning("SamPlugin: no writable folder for the ASF-ui menu link.");
	}

	private static string? FindAsfUiIndex() {
		// Same lookup as ASF's Kestrel setup: working directory first, then the program folder
		string[] roots = [Directory.GetCurrentDirectory(), AppContext.BaseDirectory];

		foreach (string index in roots.Select(static root => Path.Join(root, "www", "index.html"))) {
			if (File.Exists(index)) {
				return index;
			}
		}

		return null;
	}
}
