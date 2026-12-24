using Kumo.Abstractions.Http;

namespace Kumo.Running;

/// <summary>An answer a site turned away, kept by <c>SiteOptions.KeepRejected</c>.</summary>
/// <param name="Proxy">Scheme, host and port of the proxy it came through; null when direct.</param>
public sealed record RejectedResponse(Response Response, string Reason, string? Proxy);
