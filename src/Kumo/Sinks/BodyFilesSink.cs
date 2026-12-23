using Kumo.Abstractions.Pages;
using Kumo.Abstractions.Processing;

namespace Kumo.Sinks;

/// <summary>Each page's body into a file of its own under <c>directory</c>; a file is written whole or not at all.</summary>
/// <param name="name">The file's path under <c>directory</c>, e.g. from <c>page.Meta</c>; it may not lead out of it.</param>
public sealed class BodyFilesSink<TPage>(string directory, Func<TPage, string> name) : ItemSink<TPage>
	where TPage : Page
{
	private readonly string _root = Path.GetFullPath(directory) + Path.DirectorySeparatorChar;

	protected override async ValueTask WriteAsync(TPage item, ItemOrigin origin, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(item);

		var relative = name(item);
		var path = Path.GetFullPath(Path.Combine(_root, relative));
		if (!path.StartsWith(_root, StringComparison.Ordinal))
			throw new InvalidOperationException($"File name '{relative}' leads out of '{_root}'.");

		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		var part = path + ".part";
		var file = File.Create(part);
		await using (file.ConfigureAwait(false))
			await file.WriteAsync(item.Body, cancellationToken).ConfigureAwait(false);

		File.Move(part, path, overwrite: true);
	}
}
