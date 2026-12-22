using Kumo.Abstractions.Pages;

namespace Kumo.Pages.Json;

/// <summary>The document is the deserialized <typeparamref name="T"/>.</summary>
public abstract class JsonPage<T> : Page<T>
{
	private static readonly JsonPageParser<T> DefaultParser = new();

	protected override IPageParser<T> Parser => DefaultParser;
}
