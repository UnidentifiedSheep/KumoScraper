using System.Collections.Concurrent;
using System.Net;
using Kumo.Abstractions.Http;
using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;
using Kumo.Fetching;
using Kumo.Fetching.Verdicts;
using Kumo.Pipelines;
using Kumo.Running;
using Kumo.Tests.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static Kumo.Tests.Fetching.FakeHttp;
using TitlePage = Kumo.Tests.Running.KumoRunnerTests.TitlePage;

namespace Kumo.Tests.Fetching;

public sealed class HttpPipelineTests
{
	private const string Site = "shop";

	private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(20);

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	[Fact]
	public async Task Browser_headers_go_under_the_site_ones_and_a_rotated_agent_and_can_be_turned_off()
	{
		var http = new FakeHttp().On("https://shop.test/a", Ok());
		using var client = new HttpClient(http);
		var site = new SiteOptions(Site);
		var fetcher = new HttpFetcher(client, site, TimeProvider.System);

		await fetcher.FetchAsync(Get(), FetchContext.Direct, Token);
		site.Headers["Accept-Language"] = "de";
		await fetcher.FetchAsync(Get(), new FetchContext(UserAgent: "agent"), Token);
		site.Headers.Clear();
		site.BrowserHeaders = false;
		await fetcher.FetchAsync(Get(), FetchContext.Direct, Token);

		var sent = http.Requests.ToArray();
		Assert.StartsWith("Mozilla/5.0", Header(sent[0], "User-Agent"), StringComparison.Ordinal);
		Assert.Contains("text/html", Header(sent[0], "Accept"), StringComparison.Ordinal);
		Assert.Equal("en-US,en;q=0.9", Header(sent[0], "Accept-Language"));
		Assert.Equal(("agent", "de"), (Header(sent[1], "User-Agent"), Header(sent[1], "Accept-Language")));
		Assert.False(sent[2].Headers.Contains("User-Agent"));
		Assert.False(sent[2].Headers.Contains("Accept-Language"));
	}

	[Fact]
	public async Task Interceptors_wrap_attempts_in_order_and_the_journal_keeps_the_queued_request()
	{
		var http = new FakeHttp().On("https://shop.test/a", Status(HttpStatusCode.Unauthorized), Ok("<h1>a</h1>"));
		var tokens = new Tokens();
		await using var provider = await BuildAsync(
			http,
			s => s.Intercept<Recording>().Intercept<Signing>(),
			services => services.AddSingleton(tokens));

		var run = await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);

		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.Equal(["Bearer 1", "Bearer 2"], http.Requests.Select(r => Header(r, "Authorization")));
		Assert.Equal(["outer: https://shop.test/a"], tokens.Seen);
		var types = provider.GetRequiredService<TypeRegistry>();
		var entry = Assert.Single(await provider.GetRequiredService<IKumoStore>()
			.ReadAsync(run.Id, PageJournal.StageOf(types, Site, typeof(TitlePage)), 0, 10, Partition.All, Token));
		Assert.Null(new RequestSerializer(types).Deserialize(PageJournal.Read(entry).Request).Headers);
	}

	[Fact]
	public async Task An_interceptor_may_answer_itself()
	{
		var http = new FakeHttp();
		await using var provider = await BuildAsync(http, s => s.Intercept<Cached>());

		var run = await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);

		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.Empty(http.Requests);
	}

	[Fact]
	public async Task Http_handlers_from_di_see_the_kumo_request_and_the_trace_sees_what_they_did()
	{
		var http = new FakeHttp().On("https://shop.test/a", Ok("<h1>a</h1>"));
		var logs = new LogCollector();
		await using var provider = await BuildAsync(
			http,
			s =>
			{
				s.Headers["Cookie"] = "session=secret";
				s.AddHttpHandler<MetaHeader>();
			},
			services => services.AddLogging(b => b.AddProvider(logs).SetMinimumLevel(LogLevel.Debug)));

		await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);

		Assert.Equal("shop/A1", Header(Assert.Single(http.Requests), "X-Meta"));
		var sending = Assert.Single(logs.Entries, e => e.Message.StartsWith("-> GET https://shop.test/a", StringComparison.Ordinal));
		Assert.Equal((LogLevel.Debug, typeof(HttpFetcher).FullName), (sending.Level, sending.Category));
		Assert.Contains("via direct", sending.Message, StringComparison.Ordinal);
		Assert.Contains("X-Meta: shop/A1", sending.Message, StringComparison.Ordinal);
		Assert.Contains("Cookie: ***", sending.Message, StringComparison.Ordinal);
		Assert.DoesNotContain("secret", sending.Message, StringComparison.Ordinal);
		Assert.Contains(logs.Messages, m => m.StartsWith("<- 200 https://shop.test/a", StringComparison.Ordinal));
	}

	[Fact]
	public async Task A_verdict_may_give_up_sooner_than_the_site_and_classifiers_see_the_attempt()
	{
		var http = new FakeHttp().On("https://shop.test/a", Ok("<h1>country restriction</h1>"));
		var attempts = new ConcurrentQueue<int>();
		await using var provider = await BuildAsync(
			http,
			s =>
			{
				s.MaxAttempts = 5;
				s.RetryBaseDelay = TimeSpan.FromMilliseconds(1);
				s.UseClassifier<CountryRestriction>();
			},
			services => services.AddSingleton(attempts));

		var run = await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);

		Assert.Equal([1, 2], attempts);
		var failed = Assert.Single(await provider.GetRequiredService<IKumoStore>().ListRequestsAsync(run.Id, Site, RequestStatus.Failed, 10, Token));
		Assert.StartsWith("country restriction (gave up after 2 attempts)", failed.LastError, StringComparison.Ordinal);
	}

	[Fact]
	public void A_reason_tells_the_proxy_without_its_user()
	{
		var request = new QueuedRequest(1, Site, Get(), "f", RequestStatus.Leased, 1, 0, 0, DateTimeOffset.UnixEpoch, null, null, null);
		var proxy = new Proxy(new Uri("http://10.0.0.1:8080"), "user", "password");
		var attempt = new Attempt(Guid.NewGuid(), request, null, ResponseVerdict.Reject("404"), new ExponentialRetryStrategy(new SiteOptions(Site)), Proxy: proxy);

		Assert.Equal("404 (via http://10.0.0.1:8080)", attempt.Reason);
	}

	// As sent: values a header parser split are joined back without the spaces it put in.
	private static string Header(HttpRequestMessage request, string name) => string.Join(",", request.Headers.GetValues(name)).Replace("; ", ";", StringComparison.Ordinal);

	private static Request Get() => Request.Get<TitlePage>("https://shop.test/a");

	private static async Task<ServiceProvider> BuildAsync(FakeHttp http, Action<SiteOptions> site, Action<IServiceCollection>? services = null)
	{
		var collection = new ServiceCollection()
			.AddSingleton(new KumoOptions { PollInterval = Poll })
			.AddSingleton(new DomainRateLimiterOptions { MinDelay = TimeSpan.Zero });
		services?.Invoke(collection);
		var provider = collection
			.AddKumoSqliteInMemory()
			.AddKumo(k => k.AddPipeline("test", p => p.Site(Site, s =>
			{
				s.PollInterval = Poll;
				s.SetHttpHandler(() => new Shared(http)).Start(Get().With("sku", "A1"));
				site(s);
			})))
			.BuildServiceProvider();

		await provider.MigrateKumoAsync(Token);
		return provider;
	}

	public sealed class Tokens
	{
		private readonly ConcurrentQueue<string> _seen = new();
		private int _issued;

		public IReadOnlyList<string> Seen => [.. _seen];

		public string Next() => $"Bearer {Interlocked.Increment(ref _issued)}";

		public void Saw(string what) => _seen.Enqueue(what);
	}

	public sealed class Recording(Tokens tokens) : IFetchInterceptor
	{
		public Task<Response> FetchAsync(Request request, FetchContext context, FetchNext proceed, CancellationToken cancellationToken)
		{
			tokens.Saw($"outer: {request.Url}");
			return proceed(request, context, cancellationToken);
		}
	}

	public sealed class Signing(Tokens tokens) : IFetchInterceptor
	{
		public async Task<Response> FetchAsync(Request request, FetchContext context, FetchNext proceed, CancellationToken cancellationToken)
		{
			var response = await proceed(request.WithHeader("Authorization", tokens.Next()), context, cancellationToken);
			return response.StatusCode == 401
				? await proceed(request.WithHeader("Authorization", tokens.Next()), context, cancellationToken)
				: response;
		}
	}

	public sealed class Cached : IFetchInterceptor
	{
		public Task<Response> FetchAsync(Request request, FetchContext context, FetchNext proceed, CancellationToken cancellationToken)
			=> Task.FromResult(new Response { Request = request, Url = request.Url, StatusCode = 200, Body = "<h1>cached</h1>"u8.ToArray() });
	}

	public sealed class MetaHeader : DelegatingHandler
	{
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			if (request.Options.TryGetValue(KumoHttp.Request, out var kumo) && request.Options.TryGetValue(KumoHttp.Site, out var site))
				request.Headers.Add("X-Meta", $"{site}/{kumo.Meta!["sku"]}");

			return base.SendAsync(request, cancellationToken);
		}
	}

	public sealed class CountryRestriction(ConcurrentQueue<int> attempts) : IResponseClassifier
	{
		public ResponseVerdict Classify(FetchOutcome outcome)
		{
			attempts.Enqueue(outcome.Attempt);
			return ResponseVerdict.Retry("country restriction") with { MaxAttempts = 2 };
		}
	}

	private sealed class Shared(HttpMessageHandler inner) : HttpMessageHandler
	{
		private readonly HttpMessageInvoker _invoker = new(inner, disposeHandler: false);

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
			=> _invoker.SendAsync(request, cancellationToken);

		protected override void Dispose(bool disposing)
		{
			if (disposing)
				_invoker.Dispose();

			base.Dispose(disposing);
		}
	}
}
