namespace Kumo.Abstractions.Http;

public interface IRequestLimiter
{
	/// <summary>Dispose the result when the request is done.</summary>
	ValueTask<IDisposable> AcquireAsync(Request request, CancellationToken cancellationToken);

	void Report(Request request, ResponseVerdict verdict);
}
