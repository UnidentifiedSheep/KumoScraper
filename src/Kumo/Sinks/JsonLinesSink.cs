using System.Text.Json;
using Kumo.Abstractions.Processing;

namespace Kumo.Sinks;

/// <summary>One JSON object per line, appended.</summary>
public sealed class JsonLinesSink<T>(string path, JsonSerializerOptions? options = null) : ISink<T>, IDisposable
{
	private readonly JsonSerializerOptions _options = options ?? JsonSerializerOptions.Web;
	private readonly SemaphoreSlim _lock = new(1, 1);

	public async ValueTask WriteAsync(T item, CancellationToken cancellationToken)
	{
		var line = JsonSerializer.Serialize(item, _options) + "\n";

		await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			await File.AppendAllTextAsync(path, line, cancellationToken).ConfigureAwait(false);
		}
		finally
		{
			_lock.Release();
		}
	}

	public void Dispose() => _lock.Dispose();
}
