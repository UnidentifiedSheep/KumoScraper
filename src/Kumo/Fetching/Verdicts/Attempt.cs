using Kumo.Abstractions.Http;
using Kumo.Abstractions.Storage;

namespace Kumo.Fetching.Verdicts;

/// <summary>A finished download attempt and what the classifiers decided about it.</summary>
internal sealed record Attempt(Guid RunId, QueuedRequest Request, Response? Response, ResponseVerdict Verdict)
{
	public string Reason => Verdict.Reason ?? Verdict.Kind.ToString();
}
