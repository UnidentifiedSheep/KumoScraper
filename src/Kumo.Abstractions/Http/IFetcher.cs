namespace Kumo.Abstractions.Http;

/// <summary>One attempt to download a request; retries are the caller's job.</summary>
public interface IFetcher
{
	/// <summary>Any HTTP status is a response; network errors and timeouts throw.</summary>
	/// <exception cref="HttpRequestException">The request did not get a response.</exception>
	/// <exception cref="TimeoutException">No response within the timeout.</exception>
	Task<Response> FetchAsync(Request request, CancellationToken cancellationToken);
}
