namespace Kumo.Abstractions.Http;

/// <summary>Serializable request: data only, so it can be stored in the queue and resumed.</summary>
public sealed record Request
{
	/// <summary>Absolute, or relative to the page it was followed from.</summary>
	public required Uri Url { get; init; }

	public required Type PageType { get; init; }

	/// <summary>Spider method that navigates further; <c>null</c> for a leaf page.</summary>
	public string? Handler { get; init; }

	public string Method { get; init; } = "GET";

	public IReadOnlyDictionary<string, string>? Headers { get; init; }

	public ReadOnlyMemory<byte> Body { get; init; }

	/// <summary>Higher is downloaded first.</summary>
	public int Priority { get; init; }

	public bool IsNavigation => Handler is not null;
}
