namespace Kumo.Abstractions.Http;

/// <summary>What the site chose for one attempt; a fetcher of its own decides how to apply it.</summary>
public sealed record FetchContext(Proxy? Proxy = null, string? UserAgent = null)
{
	public static FetchContext Direct { get; } = new();
}
