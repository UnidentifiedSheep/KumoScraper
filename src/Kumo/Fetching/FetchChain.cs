using Kumo.Abstractions.Http;

namespace Kumo.Fetching;

/// <summary>A site's interceptors around its fetcher, the first one outermost.</summary>
internal sealed class FetchChain : IFetcher
{
	private readonly FetchNext _first;

	public FetchChain(IReadOnlyList<IFetchInterceptor> interceptors, IFetcher fetcher)
	{
		FetchNext next = fetcher.FetchAsync;
		for (var index = interceptors.Count - 1; index >= 0; index--)
		{
			var interceptor = interceptors[index];
			var inner = next;
			next = (request, context, token) => interceptor.FetchAsync(request, context, inner, token);
		}

		_first = next;
	}

	public async Task<Response> FetchAsync(Request request, FetchContext context, CancellationToken cancellationToken)
	{
		var response = await _first(request, context, cancellationToken).ConfigureAwait(false);
		return response.Request == request
			? response
			: new Response
			{
				Request = request,
				Url = response.Url,
				StatusCode = response.StatusCode,
				Headers = response.Headers,
				Body = response.Body,
				FetchedAt = response.FetchedAt,
			};
	}
}
