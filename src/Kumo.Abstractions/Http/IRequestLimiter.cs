namespace Kumo.Abstractions.Http;

/// <summary>Decides when a request may go out, and learns from how the site answered.</summary>
public interface IRequestLimiter
{
	/// <summary>Waits for a slot; dispose the result when the request is done.</summary>
	ValueTask<IDisposable> AcquireAsync(Request request, CancellationToken cancellationToken);

	/// <summary>Feedback: <see cref="ResponseVerdictKind.Blocked"/> means slow down for this host.</summary>
	void Report(Request request, ResponseVerdict verdict);
}
