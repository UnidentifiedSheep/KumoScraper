using Kumo.Abstractions.Http;
using Kumo.Abstractions.Storage;

namespace Kumo.Fetching.Verdicts;

internal sealed record Attempt(
	Guid RunId,
	QueuedRequest Request,
	Response? Response,
	ResponseVerdict Verdict,
	IRetryStrategy Retries,
	DirectSinks? Direct = null,
	Proxy? Proxy = null,
	SiteOptions? Site = null)
{
	/// <summary>With the proxy it went through, so a bad answer can be told from a bad proxy.</summary>
	public string Reason => (Verdict.Reason ?? Verdict.Kind.ToString()) + (Proxy is { } proxy ? $" (via {KumoHttp.Describe(proxy)})" : "");
}
