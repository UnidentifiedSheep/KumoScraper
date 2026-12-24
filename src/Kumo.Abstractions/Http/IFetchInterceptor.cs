namespace Kumo.Abstractions.Http;

/// <summary>The rest of the chain: the next interceptor, at the end the site's fetcher.</summary>
public delegate Task<Response> FetchNext(Request request, FetchContext context, CancellationToken cancellationToken);

/// <summary>Around every attempt of a site: may change the request or its context, call <c>proceed</c> again or answer itself.</summary>
public interface IFetchInterceptor
{
	/// <summary>The journal keeps the queued request, not one changed here, so a token put in a header is not stored.</summary>
	Task<Response> FetchAsync(Request request, FetchContext context, FetchNext proceed, CancellationToken cancellationToken);
}
