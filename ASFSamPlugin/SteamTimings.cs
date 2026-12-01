using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;

namespace ASFSamPlugin;

/// <summary>How long the Steam calls behind one API request took. The controller logs them and sends them back as a Server-Timing header, which browsers show in their developer tools (Network, Timing).</summary>
internal sealed class SteamTimings {
	private readonly List<(string Name, TimeSpan Duration, string? Detail)> Entries = [];
	private readonly Stopwatch Total = Stopwatch.StartNew();

	/// <summary>Records one call. Calls with the same name (one per progress batch, say) are added up in the log line.</summary>
	internal void Add(string name, TimeSpan duration, string? detail = null) {
		ArgumentException.ThrowIfNullOrEmpty(name);

		lock (Entries) {
			Entries.Add((name, duration, detail));
		}
	}

	/// <summary>Server-Timing header value: every call, then the whole request as "total". Repeated names get a number (progress-1, progress-2, ...).</summary>
	internal string ToServerTiming() {
		List<(string Name, TimeSpan Duration, string? Detail)> entries = Snapshot();
		Dictionary<string, int> seen = new(StringComparer.Ordinal);
		HashSet<string> repeated = entries.GroupBy(static entry => entry.Name).Where(static group => group.Count() > 1).Select(static group => group.Key).ToHashSet(StringComparer.Ordinal);
		List<string> parts = new(entries.Count + 1);

		foreach ((string name, TimeSpan duration, string? detail) in entries) {
			string metric = name;

			if (repeated.Contains(name)) {
				seen[name] = seen.GetValueOrDefault(name) + 1;
				metric = $"{name}-{seen[name].ToString(CultureInfo.InvariantCulture)}";
			}

			string description = detail != null ? $";desc=\"{detail.Replace("\"", "'", StringComparison.Ordinal)}\"" : "";
			parts.Add($"{metric};dur={Milliseconds(duration)}{description}");
		}

		parts.Add($"total;dur={Milliseconds(Total.Elapsed)}");

		return string.Join(", ", parts);
	}

	/// <summary>One readable line for ASF's log, e.g. "owned 312 ms (1523 games), progress 4210 ms over 16 calls (201 to 480 ms each), total 4561 ms".</summary>
	internal string ToLogLine() {
		List<string> parts = [];

		foreach (IGrouping<string, (string Name, TimeSpan Duration, string? Detail)> group in Snapshot().GroupBy(static entry => entry.Name)) {
			(string Name, TimeSpan Duration, string? Detail)[] calls = group.ToArray();
			TimeSpan sum = TimeSpan.FromTicks(calls.Sum(static call => call.Duration.Ticks));

			if (calls.Length == 1) {
				parts.Add(calls[0].Detail != null ? $"{group.Key} {Milliseconds(sum)} ms ({calls[0].Detail})" : $"{group.Key} {Milliseconds(sum)} ms");
			} else {
				// A loop rather than Enumerable.Min/Max with a selector: the trimmed ASF build doesn't include them
				TimeSpan fastest = TimeSpan.MaxValue, slowest = TimeSpan.Zero;

				foreach ((_, TimeSpan duration, _) in calls) {
					fastest = duration < fastest ? duration : fastest;
					slowest = duration > slowest ? duration : slowest;
				}

				parts.Add($"{group.Key} {Milliseconds(sum)} ms over {calls.Length.ToString(CultureInfo.InvariantCulture)} calls ({Milliseconds(fastest)} to {Milliseconds(slowest)} ms each)");
			}
		}

		parts.Add($"total {Milliseconds(Total.Elapsed)} ms");

		return string.Join(", ", parts);
	}

	private static string Milliseconds(TimeSpan duration) => Math.Round(duration.TotalMilliseconds).ToString(CultureInfo.InvariantCulture);

	private List<(string Name, TimeSpan Duration, string? Detail)> Snapshot() {
		lock (Entries) {
			return [.. Entries];
		}
	}
}
