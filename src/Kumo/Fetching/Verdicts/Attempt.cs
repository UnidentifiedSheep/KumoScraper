using Kumo.Abstractions.Http;
using Kumo.Abstractions.Storage;

namespace Kumo.Fetching.Verdicts;

/// <summary>A finished download attempt, what the classifiers decided about it, and the site's retry strategy.</summary>
internal sealed record Attempt(Guid RunId, QueuedRequest Request, Response? Response, ResponseVerdict Verdict, IRetryStrategy Retries)
{
	public string Reason => Verdict.Reason ?? Verdict.Kind.ToString();
}
