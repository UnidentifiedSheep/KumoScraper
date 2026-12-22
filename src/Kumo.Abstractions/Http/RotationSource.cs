namespace Kumo.Abstractions.Http;

/// <summary>Where a site's list of proxies or user agents comes from.</summary>
public sealed record RotationSource(string Site, string? File);
