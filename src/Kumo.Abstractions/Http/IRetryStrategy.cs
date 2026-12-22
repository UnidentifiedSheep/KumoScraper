using Kumo.Abstractions.Storage;

namespace Kumo.Abstractions.Http;

public interface IRetryStrategy
{
	/// <summary><c>null</c> — give up and mark the request failed.</summary>
	DateTimeOffset? NextAttempt(QueuedRequest request, ResponseVerdict verdict, DateTimeOffset now);
}
