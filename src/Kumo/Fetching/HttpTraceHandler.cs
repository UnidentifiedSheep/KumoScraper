using System.Collections.Frozen;
using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Kumo.Fetching;

/// <summary>Innermost of a site's HTTP handlers: at Debug, each request as it goes out, after every handler, and its answer.</summary>
internal sealed partial class HttpTraceHandler(ILogger logger) : DelegatingHandler
{
	private static readonly FrozenSet<string> Secret = FrozenSet.Create(StringComparer.OrdinalIgnoreCase, "Authorization", "Proxy-Authorization", "Cookie");

	protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
	{
		if (!logger.IsEnabled(LogLevel.Debug))
			return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

		var proxy = request.Options.TryGetValue(KumoHttp.Proxy, out var chosen) ? KumoHttp.Describe(chosen) : "direct";
		var headers = Headers(request);
		LogSending(logger, request.Method, request.RequestUri, request.Version, proxy, headers);
		var started = Stopwatch.GetTimestamp();
		var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
		var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
		LogReceived(logger, (int)response.StatusCode, request.RequestUri, response.Version, elapsed);
		return response;
	}

	private static string Headers(HttpRequestMessage request)
		=> string.Join(
			"; ",
			request.Headers.Concat(request.Content?.Headers ?? Enumerable.Empty<KeyValuePair<string, IEnumerable<string>>>())
				.Select(h => $"{h.Key}: {(Secret.Contains(h.Key) ? "***" : string.Join(", ", h.Value))}"));

	[LoggerMessage(Level = LogLevel.Debug, Message = "-> {Method} {Url} HTTP/{Version} via {Proxy}; {Headers}")]
	private static partial void LogSending(ILogger logger, HttpMethod method, Uri? url, Version version, string proxy, string headers);

	[LoggerMessage(Level = LogLevel.Debug, Message = "<- {Status} {Url} HTTP/{Version} in {Elapsed:0} ms")]
	private static partial void LogReceived(ILogger logger, int status, Uri? url, Version version, double elapsed);
}
