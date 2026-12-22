namespace Kumo.Abstractions.Http;

public interface IUserAgentProvider
{
	/// <summary>Once when a run starts, before the first request; a failure fails the run.</summary>
	ValueTask InitializeAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;

	ValueTask<string> GetUserAgentAsync(Request request, CancellationToken cancellationToken);
}
