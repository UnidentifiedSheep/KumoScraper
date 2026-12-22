using System.Text;
using Kumo.Abstractions.Processing;

namespace Kumo.Sinks;

/// <summary>Writes a run into <c>{path}.{run}.part</c>, moved over <c>path</c> only when the run finishes well; one instance per file.</summary>
public abstract class FileSink<T>(string path) : ISink<T>, IDisposable
{
	private readonly SemaphoreSlim _lock = new(1, 1);
	private readonly HashSet<Guid> _checked = [];

	public string Path { get; } = !string.IsNullOrWhiteSpace(path) ? path : throw new ArgumentException("A file sink needs a path.", nameof(path));

	public string PartOf(Guid runId) => $"{Path}.{runId:N}.part";

	public async ValueTask WriteAsync(IReadOnlyList<SinkItem<T>> batch, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(batch);
		if (batch.Count == 0)
			return;

		var part = PartOf(batch[0].Origin.RunId);
		await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			if (_checked.Add(batch[0].Origin.RunId))
				DropTornLine(part);

			var starts = !File.Exists(part);
			if (starts && System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(part)) is { } directory)
				Directory.CreateDirectory(directory);

			await File.AppendAllTextAsync(part, Format(batch.Select(i => i.Item), starts), Encoding.UTF8, cancellationToken)
				.ConfigureAwait(false);
		}
		finally
		{
			_lock.Release();
		}
	}

	/// <summary>A run that wrote nothing here leaves the file as it was.</summary>
	public async ValueTask CompleteAsync(SinkCompletion completion, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(completion);

		await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			var part = PartOf(completion.RunId);
			if (File.Exists(part))
				File.Move(part, Path, overwrite: true);
		}
		finally
		{
			_lock.Release();
		}
	}

	public void Dispose()
	{
		_lock.Dispose();
		GC.SuppressFinalize(this);
	}

	/// <summary>Text for the items, ending with a line break; <paramref name="startsFile"/> — the first text of the file.</summary>
	protected abstract string Format(IEnumerable<T> items, bool startsFile);

	// A crash in the middle of a write leaves half a line; a resumed run would glue its first line to it.
	private static void DropTornLine(string part)
	{
		if (!File.Exists(part))
			return;

		using var file = new FileStream(part, FileMode.Open, FileAccess.ReadWrite);
		if (file.Length == 0)
			return;

		var end = file.Length;
		var buffer = new byte[1];
		while (end > 0)
		{
			file.Position = end - 1;
			file.ReadExactly(buffer);
			if (buffer[0] == (byte)'\n')
				break;

			end--;
		}

		file.SetLength(end);
	}
}
