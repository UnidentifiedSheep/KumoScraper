using Kumo.Abstractions.Http;

namespace Kumo.Fetching;

public sealed class HttpFetcher(HttpClient client, SiteOptions options, TimeProvider time) : IFetcher
{
	public async Task<Response> FetchAsync(Request request, FetchContext context, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(request);
		ArgumentNullException.ThrowIfNull(context);

		if (!request.Url.IsAbsoluteUri)
			throw new ArgumentException($"'{request.Url}' is relative; resolve it before fetching.", nameof(request));

		// Set inside this async method, so it holds for this attempt only.
		ContextProxy.Current = context.Proxy;
		using var message = CreateMessage(request, context);
		using var timeout = new CancellationTokenSource(options.Timeout, time);
		using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);

		try
		{
			using var response = await client
				.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, linked.Token)
				.ConfigureAwait(false);

			var body = await ReadBodyAsync(response.Content, linked.Token).ConfigureAwait(false);

			return new Response
			{
				Request = request,
				Url = response.RequestMessage?.RequestUri ?? request.Url,
				StatusCode = (int)response.StatusCode,
				Headers = Headers(response),
				Body = body,
				FetchedAt = time.GetUtcNow(),
			};
		}
		catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
		{
			throw new TimeoutException($"No response from '{request.Url}' within {options.Timeout}.");
		}
	}

	// The request's headers win, then the site's, then the rotated user agent, then what a browser sends.
	private HttpRequestMessage CreateMessage(Request request, FetchContext context)
	{
		var message = new HttpRequestMessage(new HttpMethod(request.Method), request.Url);
		var headers = new Dictionary<string, string>(options.Headers, StringComparer.OrdinalIgnoreCase);
		foreach (var (name, value) in request.Headers ?? new Dictionary<string, string>())
			headers[name] = value;

		if (context.UserAgent is { } userAgent)
			headers.TryAdd("User-Agent", userAgent);

		if (options.BrowserHeaders)
		{
			foreach (var (name, value) in DefaultBrowserHeaders.All)
				headers.TryAdd(name, value);
		}

		message.Options.Set(KumoHttp.Request, request);
		message.Options.Set(KumoHttp.Site, options.Name);
		if (context.Proxy is { } proxy)
			message.Options.Set(KumoHttp.Proxy, proxy);

		if (!request.Body.IsEmpty)
			message.Content = new ReadOnlyMemoryContent(request.Body);

		foreach (var (name, value) in headers)
		{
			if (!message.Headers.TryAddWithoutValidation(name, value))
				message.Content?.Headers.TryAddWithoutValidation(name, value);
		}

		return message;
	}

	private async Task<byte[]> ReadBodyAsync(HttpContent content, CancellationToken cancellationToken)
	{
		if (content.Headers.ContentLength > options.MaxBodyBytes)
			throw new InvalidDataException($"Body of {content.Headers.ContentLength} bytes is over the limit of {options.MaxBodyBytes}.");

		var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
		await using (stream.ConfigureAwait(false))
		{
			using var body = new MemoryStream();
			var buffer = new byte[81920];
			int read;
			while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
			{
				if (body.Length + read > options.MaxBodyBytes)
					throw new InvalidDataException($"Body is over the limit of {options.MaxBodyBytes} bytes.");

				body.Write(buffer, 0, read);
			}

			return body.ToArray();
		}
	}

	private static Dictionary<string, string> Headers(HttpResponseMessage response)
		=> response.Headers
			.Concat(response.Content.Headers)
			.GroupBy(h => h.Key, StringComparer.OrdinalIgnoreCase)
			.ToDictionary(g => g.Key, g => string.Join(", ", g.SelectMany(h => h.Value)), StringComparer.OrdinalIgnoreCase);
}
