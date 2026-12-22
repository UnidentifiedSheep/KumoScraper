using System.Net;
using Kumo.Abstractions.Http;
using Kumo.Fetching;
using Kumo.Pages.Html;
using Kumo.Rotation;
using Kumo.Tests.Fetching;
using Microsoft.Extensions.Time.Testing;

namespace Kumo.Tests.Rotation;

public sealed class ProxyAndUserAgentTests : IDisposable
{
	private static readonly Proxy A = new(new Uri("http://10.0.0.1:8080"));
	private static readonly Proxy B = new(new Uri("http://10.0.0.2:8080"));

	private readonly FakeTimeProvider _time = new();
	private readonly string _file = Path.Combine(Path.GetTempPath(), $"kumo-rotation-{Guid.NewGuid():N}.json");

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	public void Dispose() => File.Delete(_file);

	[Theory]
	[InlineData(ResponseVerdictKind.Blocked, false)]
	[InlineData(ResponseVerdictKind.Retry, true)]
	public async Task Proxy_that_was_blocked_or_gave_no_response_rests(ResponseVerdictKind kind, bool failedToConnect)
	{
		var provider = await ProviderAsync();
		var request = Get();
		var response = failedToConnect ? null : Response(request);
		var error = failedToConnect ? new HttpRequestException("connection refused") : null;

		provider.Report(A, new FetchOutcome(request, response, error, new ResponseVerdict(kind)));

		Assert.Equal([B, B], [await provider.GetProxyAsync(request, Token), await provider.GetProxyAsync(request, Token)]);
		_time.Advance(TimeSpan.FromMinutes(5));
		Assert.Contains(A, new[] { await provider.GetProxyAsync(request, Token), await provider.GetProxyAsync(request, Token) });
	}

	[Fact]
	public async Task Proxy_stays_when_the_site_answered_or_the_body_was_too_big()
	{
		var provider = await ProviderAsync();
		var request = Get();

		provider.Report(A, new FetchOutcome(request, Response(request), null, ResponseVerdict.Retry("HTTP 503")));
		provider.Report(A, new FetchOutcome(request, null, new InvalidDataException("too big"), ResponseVerdict.Fail("too big")));

		Assert.Contains(A, new[] { await provider.GetProxyAsync(request, Token), await provider.GetProxyAsync(request, Token) });
	}

	[Fact]
	public async Task Proxies_load_from_objects_with_credentials_and_socks()
	{
		await File.WriteAllTextAsync(_file, """
			[{ "address": "http://1.2.3.4:8080", "user": "u", "password": "s3cret" }, { "address": "socks5://5.6.7.8:1080" }]
			""", Token);

		var proxies = await new JsonProxyLoader<RotatingProxyProvider>().LoadAsync(new RotationSource("shop", _file), Token);

		Assert.Equal([new Proxy(new Uri("http://1.2.3.4:8080"), "u", "s3cret"), new Proxy(new Uri("socks5://5.6.7.8:1080"))], proxies);
		Assert.DoesNotContain("s3cret", proxies[0].ToString(), StringComparison.Ordinal);
	}

	[Theory]
	[InlineData("""["http://1.2.3.4:8080"]""")]
	[InlineData("""[{ "address": "ftp://1.2.3.4" }]""")]
	[InlineData("""[{ "address": "/relative" }]""")]
	[InlineData("[]")]
	[InlineData("{")]
	public async Task Bad_proxy_file_says_what_is_wrong(string json)
	{
		await File.WriteAllTextAsync(_file, json, Token);

		var error = await Assert.ThrowsAsync<InvalidDataException>(
			() => new JsonProxyLoader<RotatingProxyProvider>().LoadAsync(new RotationSource("shop", _file), Token).AsTask());

		Assert.Contains(_file, error.Message, StringComparison.Ordinal);
	}

	[Fact]
	public async Task Missing_file_or_no_file_set_fails()
	{
		await Assert.ThrowsAsync<FileNotFoundException>(
			() => new JsonProxyLoader<RotatingProxyProvider>().LoadAsync(new RotationSource("shop", _file), Token).AsTask());
		await Assert.ThrowsAsync<InvalidOperationException>(
			() => new JsonUserAgentLoader<RotatingUserAgentProvider>().LoadAsync(new RotationSource("shop", null), Token).AsTask());
	}

	[Fact]
	public async Task User_agents_load_and_come_by_turns_but_a_blank_one_fails()
	{
		await File.WriteAllTextAsync(_file, """["agent one", "agent two"]""", Token);
		var site = new SiteOptions("shop").SetUserAgents(_file);
		var provider = new RotatingUserAgentProvider(new JsonUserAgentLoader<RotatingUserAgentProvider>(), site, _time);
		await provider.InitializeAsync(Token);

		Assert.Equal(["agent one", "agent two", "agent one"], [await Agent(), await Agent(), await Agent()]);

		await File.WriteAllTextAsync(_file, """["agent", " "]""", Token);
		await Assert.ThrowsAsync<InvalidDataException>(() => provider.InitializeAsync(Token).AsTask());

		async Task<string> Agent() => await provider.GetUserAgentAsync(Get(), Token);
	}

	[Fact]
	public async Task User_agent_of_the_request_or_site_wins_over_the_rotation()
	{
		var http = new FakeHttp().On("https://shop.test/a", FakeHttp.Ok());
		var site = new SiteOptions("shop");
		using var client = new HttpClient(http);
		var fetcher = new HttpFetcher(client, site, _time);

		await fetcher.FetchAsync(Get(), new FetchContext(UserAgent: "rotated"), Token);
		site.Headers["User-Agent"] = "site";
		await fetcher.FetchAsync(Get(), new FetchContext(UserAgent: "rotated"), Token);
		await fetcher.FetchAsync(Get() with { Headers = new Dictionary<string, string> { ["User-Agent"] = "request" } }, new FetchContext(UserAgent: "rotated"), Token);

		Assert.Equal(["rotated", "site", "request"], http.Requests.Select(r => r.Headers.UserAgent.ToString()));
	}

	private async Task<RotatingProxyProvider> ProviderAsync()
	{
		var provider = new RotatingProxyProvider(new Fixed(), new SiteOptions("shop"), _time);
		await provider.InitializeAsync(Token);
		return provider;
	}

	private static Request Get() => Request.Get<TestPage>("https://shop.test/a");

	private static Response Response(Request request)
		=> new()
		{
			Request = request,
			Url = request.Url,
			StatusCode = (int)HttpStatusCode.ServiceUnavailable,
			Headers = new Dictionary<string, string>(),
			Body = Array.Empty<byte>(),
			FetchedAt = DateTimeOffset.UnixEpoch,
		};

	private sealed class Fixed : IProxyLoader<RotatingProxyProvider>
	{
		public ValueTask<IReadOnlyList<Proxy>> LoadAsync(RotationSource source, CancellationToken cancellationToken)
			=> ValueTask.FromResult<IReadOnlyList<Proxy>>([A, B]);
	}

	private sealed class TestPage : HtmlPage;
}
