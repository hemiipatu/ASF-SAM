using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ASFSamPlugin;

/// <summary>Where the plugin keeps its own files, and how it writes them.</summary>
internal static class PluginFiles {
	internal const string SchedulesFolder = "schedules";

	/// <summary>The folder the plugin's DLL is in, or null when unknown.</summary>
	internal static string? PluginDirectory => Path.GetDirectoryName(typeof(PluginFiles).Assembly.Location) is { Length: > 0 } directory ? directory : null;

	/// <summary>Places for a folder of the plugin's own, best first: next to the DLL or, when ASF can't write there (e.g. under Program Files), %LOCALAPPDATA%.</summary>
	internal static IReadOnlyList<string> FolderCandidates(string pluginDirectory, string name) => [
		Path.Join(pluginDirectory, name),
		Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ASFSamPlugin", name)
	];

	/// <summary>Writes a whole file, by way of a temporary one: a crash leaves the old file or the new one, never half of it.</summary>
	internal static void Write(string path, string text) {
		string temp = path + ".tmp";

		// File.WriteAllText is trimmed out of ASF's OS builds, so write through a FileStream
		byte[] bytes = Encoding.UTF8.GetBytes(text);

		using (FileStream stream = new(temp, FileMode.Create, FileAccess.Write, FileShare.None)) {
			stream.Write(bytes, 0, bytes.Length);
			stream.Flush(true);
		}

		File.Move(temp, path, true);
	}
}
