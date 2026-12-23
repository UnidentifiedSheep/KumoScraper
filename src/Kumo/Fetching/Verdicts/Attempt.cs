using Kumo.Abstractions.Http;
using Kumo.Abstractions.Storage;

namespace Kumo.Fetching.Verdicts;

internal sealed record Attempt(
	Guid RunId,
	QueuedRequest Request,
	Response? Response,
	ResponseVerdict Verdict,
	IRetryStrategy Retries,
	DirectSinks? Direct = null)
{
	public string Reason => Verdict.Reason ?? Verdict.Kind.ToString();
}
