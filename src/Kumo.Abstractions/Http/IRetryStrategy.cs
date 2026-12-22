using Kumo.Abstractions.Storage;

namespace Kumo.Abstractions.Http;

/// <summary>When to try a request again after <c>Retry</c> or <c>Blocked</c>, and when to give up.</summary>
public interface IRetryStrategy
{
	/// <returns>The time of the next attempt, or <c>null</c> to give up and mark the request failed.</returns>
	DateTimeOffset? NextAttempt(QueuedRequest request, ResponseVerdict verdict, DateTimeOffset now);
}
