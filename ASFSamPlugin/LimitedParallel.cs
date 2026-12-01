using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ASFSamPlugin;

/// <summary>Runs async work for many items with at most a few in flight at once. Results come back in item order.</summary>
internal static class LimitedParallel {
	internal static async Task<TResult[]> RunAsync<TItem, TResult>(IReadOnlyList<TItem> items, int limit, Func<TItem, Task<TResult>> run) {
		ArgumentNullException.ThrowIfNull(items);
		ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
		ArgumentNullException.ThrowIfNull(run);

		using SemaphoreSlim slots = new(limit, limit);
		Task<TResult>[] tasks = new Task<TResult>[items.Count];

		for (int i = 0; i < items.Count; i++) {
			tasks[i] = RunOne(items[i]);
		}

		return await Task.WhenAll(tasks).ConfigureAwait(false);

		async Task<TResult> RunOne(TItem item) {
			await slots.WaitAsync(CancellationToken.None).ConfigureAwait(false);

			try {
				return await run(item).ConfigureAwait(false);
			} finally {
				slots.Release();
			}
		}
	}
}
