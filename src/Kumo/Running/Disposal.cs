namespace Kumo.Running;

internal static class Disposal
{
	public static async ValueTask DisposeIfDisposableAsync(this object? owned)
	{
		switch (owned)
		{
			case IAsyncDisposable asyncDisposable:
				await asyncDisposable.DisposeAsync().ConfigureAwait(false);
				break;
			case IDisposable disposable:
				disposable.Dispose();
				break;
		}
	}

	public static async ValueTask DisposeAllAsync(this IEnumerable<object> owned)
	{
		foreach (var item in owned)
			await item.DisposeIfDisposableAsync().ConfigureAwait(false);
	}
}
