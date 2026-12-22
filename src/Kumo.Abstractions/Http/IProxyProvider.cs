namespace Kumo.Abstractions.Http;

public interface IProxyProvider
{
	/// <summary>Once when a run starts, before the first request; a failure fails the run.</summary>
	ValueTask InitializeAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;

	ValueTask<Proxy> GetProxyAsync(Request request, CancellationToken cancellationToken);

	/// <summary>How an attempt through <paramref name="proxy"/> ended, with its final verdict.</summary>
	void Report(Proxy proxy, FetchOutcome outcome)
	{
	}
}
