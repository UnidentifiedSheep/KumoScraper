namespace Kumo.Abstractions.Http;

/// <summary>One attempt; retries are the caller's job.</summary>
public interface IFetcher
{
	/// <summary>Any HTTP status is a response; network errors and timeouts throw.</summary>
	Task<Response> FetchAsync(Request request, FetchContext context, CancellationToken cancellationToken);
}
