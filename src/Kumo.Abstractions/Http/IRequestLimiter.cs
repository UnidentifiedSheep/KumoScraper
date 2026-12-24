namespace Kumo.Abstractions.Http;

/// <summary>Created for each site and run, like the site's other components; keep state shared between sites in a singleton of your own.</summary>
public interface IRequestLimiter
{
	/// <summary>Dispose the result when the request is done; <paramref name="context"/> has the proxy chosen for it.</summary>
	ValueTask<IDisposable> AcquireAsync(Request request, FetchContext context, CancellationToken cancellationToken);

	void Report(Request request, FetchContext context, ResponseVerdict verdict);

	/// <summary>The whole outcome, e.g. to tell a missed answer from a bad one; by default just its verdict.</summary>
	void Report(FetchContext context, FetchOutcome outcome)
	{
		ArgumentNullException.ThrowIfNull(outcome);
		Report(outcome.Request, context, outcome.Verdict);
	}
}
