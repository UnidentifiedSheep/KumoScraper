using System.Net;
using System.Text;
using Kumo.Abstractions.Http;
using Kumo.Abstractions.Storage;
using Kumo.Fetching;
using Kumo.Pages.Html;
using static Kumo.Tests.Fetching.FakeHttp;
using ListingPage = Kumo.Tests.Fetching.FetchingBench.ListingPage;
using ProductPage = Kumo.Tests.Fetching.FetchingBench.ProductPage;

namespace Kumo.Tests.Fetching;

public sealed class SiteFetcherTests
{
	private const string Url = "https://shop.test/p/1";

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	[Fact]
	public async Task Page_is_journaled_with_its_body()
	{
		await using var bench = await FetchingBench.CreateAsync();
		bench.Http.On(Url, Ok("<h1>OC90</h1>"));
		await bench.EnqueueAsync(Request.Get<ProductPage>(Url));

		await bench.Fetcher.RunUntilIdleAsync(bench.RunId, Token);

		Assert.Equal(1, (await bench.CountsAsync()).Done);
		var entry = Assert.Single(await bench.PagesAsync<ProductPage>());
		using var page = Assert.IsType<ProductPage>(await bench.Loader.LoadAsync(bench.RunId, entry, 0, Token));
		Assert.Equal("OC90", page.Document.Text("h1"));
		Assert.Equal(Url, page.Url.ToString());
		Assert.Equal(typeof(ProductPage), page.Response.Request.PageType);
	}

	[Fact]
	public async Task Redirect_keeps_the_final_url()
	{
		await using var bench = await FetchingBench.CreateAsync();
		bench.Http.On(Url, RedirectedTo("https://shop.test/p/1-oil-filter"));
		await bench.EnqueueAsync(Request.Get<ProductPage>(Url));

		await bench.ProcessDueAsync();

		using var page = await bench.Loader.LoadAsync(bench.RunId, Assert.Single(await bench.PagesAsync<ProductPage>()), 0, Token);
		Assert.Equal("https://shop.test/p/1-oil-filter", page.Url.ToString());
		Assert.Equal(Url, page.Response.Request.Url.ToString());
	}

	[Fact]
	public async Task Server_error_goes_back_to_the_queue_and_succeeds_later()
	{
		await using var bench = await FetchingBench.CreateAsync();
		bench.Http.On(Url, Status(HttpStatusCode.ServiceUnavailable), Ok());
		await bench.EnqueueAsync(Request.Get<ProductPage>(Url));

		await bench.ProcessDueAsync();
		var waiting = await bench.OnlyRequestAsync(RequestStatus.Pending);
		Assert.Equal("HTTP 503", waiting.LastError);
		Assert.Equal(0, await bench.ProcessDueAsync());

		bench.Time.Advance(TimeSpan.FromSeconds(3));
		await bench.ProcessDueAsync();

		Assert.Equal(1, (await bench.CountsAsync()).Done);
		Assert.Equal(2, bench.Http.CallsTo(Url));
		Assert.Single(await bench.PagesAsync<ProductPage>());
	}

	[Fact]
	public async Task Too_many_requests_waits_for_retry_after()
	{
		await using var bench = await FetchingBench.CreateAsync();
		bench.Http.On(Url, Status(HttpStatusCode.TooManyRequests, "", ("Retry-After", "120")), Ok());
		await bench.EnqueueAsync(Request.Get<ProductPage>(Url));

		await bench.ProcessDueAsync();
		bench.Time.Advance(TimeSpan.FromSeconds(119));
		Assert.Equal(0, await bench.ProcessDueAsync());

		bench.Time.Advance(TimeSpan.FromSeconds(1));
		await bench.ProcessDueAsync();

		Assert.Equal(1, (await bench.CountsAsync()).Done);
	}

	[Theory]
	[InlineData(HttpStatusCode.NotFound, RequestStatus.Rejected)]
	[InlineData(HttpStatusCode.Gone, RequestStatus.Rejected)]
	[InlineData(HttpStatusCode.Forbidden, RequestStatus.Failed)]
	[InlineData(HttpStatusCode.BadRequest, RequestStatus.Failed)]
	public async Task Permanent_statuses_are_not_retried(HttpStatusCode code, RequestStatus status)
	{
		await using var bench = await FetchingBench.CreateAsync();
		bench.Http.On(Url, Status(code));
		await bench.EnqueueAsync(Request.Get<ProductPage>(Url));

		await bench.Fetcher.RunUntilIdleAsync(bench.RunId, Token);

		Assert.Equal($"HTTP {(int)code}", (await bench.OnlyRequestAsync(status)).LastError);
		Assert.Equal(1, bench.Http.CallsTo(Url));
		Assert.Empty(await bench.PagesAsync<ProductPage>());
	}

	[Fact]
	public async Task Gives_up_after_max_attempts()
	{
		await using var bench = await FetchingBench.CreateAsync(b => b.Options.MaxAttempts = 3);
		bench.Http.On(Url, Status(HttpStatusCode.InternalServerError));
		await bench.EnqueueAsync(Request.Get<ProductPage>(Url));

		for (var i = 0; i < 3; i++)
		{
			await bench.ProcessDueAsync();
			bench.Time.Advance(TimeSpan.FromMinutes(10));
		}

		var failed = await bench.OnlyRequestAsync(RequestStatus.Failed);
		Assert.Equal("HTTP 500 (gave up after 3 attempts)", failed.LastError);
		Assert.Equal(3, bench.Http.CallsTo(Url));
	}

	[Fact]
	public async Task Own_retry_strategy_decides()
	{
		await using var bench = await FetchingBench.CreateAsync(b => b.Options.SetRetryStrategy<NeverRetry>());
		bench.Http.On(Url, Status(HttpStatusCode.ServiceUnavailable));
		await bench.EnqueueAsync(Request.Get<ProductPage>(Url));

		await bench.ProcessDueAsync();

		Assert.Equal("HTTP 503 (gave up after 1 attempts)", (await bench.OnlyRequestAsync(RequestStatus.Failed)).LastError);
	}

	[Fact]
	public async Task Network_error_is_retried()
	{
		await using var bench = await FetchingBench.CreateAsync();
		bench.Http.On(Url, Throws(new HttpRequestException("connection reset")), Ok());
		await bench.EnqueueAsync(Request.Get<ProductPage>(Url));

		await bench.ProcessDueAsync();
		Assert.Contains("connection reset", (await bench.OnlyRequestAsync(RequestStatus.Pending)).LastError, StringComparison.Ordinal);

		bench.Time.Advance(TimeSpan.FromSeconds(3));
		await bench.ProcessDueAsync();
		Assert.Equal(1, (await bench.CountsAsync()).Done);
	}

	[Fact]
	public async Task Timeout_is_retried()
	{
		await using var bench = await FetchingBench.CreateAsync(b => b.Options.Timeout = TimeSpan.FromSeconds(10));
		bench.Http.On(Url, Hangs());
		await bench.EnqueueAsync(Request.Get<ProductPage>(Url));

		await bench.AdvanceUntilAsync(bench.ProcessDueAsync(), TimeSpan.FromSeconds(1));

		Assert.StartsWith("TimeoutException", (await bench.OnlyRequestAsync(RequestStatus.Pending)).LastError, StringComparison.Ordinal);
	}

	[Fact]
	public async Task Body_over_the_limit_fails()
	{
		await using var bench = await FetchingBench.CreateAsync(b => b.Options.MaxBodyBytes = 10);
		bench.Http.On(Url, Ok(new string('x', 100)));
		await bench.EnqueueAsync(Request.Get<ProductPage>(Url));

		await bench.ProcessDueAsync();

		Assert.Contains("over the limit", (await bench.OnlyRequestAsync(RequestStatus.Failed)).LastError, StringComparison.Ordinal);
	}

	[Fact]
	public async Task Classifiers_can_block_and_reject_pages_that_look_fine()
	{
		// Both requests go to one host: without this the captcha would pause it and the other would wait on the fake clock.
		await using var bench = await FetchingBench.CreateAsync(b =>
		{
			b.LimiterOptions.BlockedPause = TimeSpan.Zero;
			b.Options.UseClassifier<DefaultResponseClassifier>().UseClassifier<CaptchaDetector>().UseClassifier<SoftNotFound>();
		});
		const string captcha = "https://shop.test/p/captcha";
		const string missing = "https://shop.test/p/missing";
		bench.Http.On(captcha, Ok("<div class='g-recaptcha'></div>"), Ok("<h1>ok</h1>"));
		bench.Http.On(missing, Ok("<p>Товар не найден</p>"));
		await bench.EnqueueAsync(Request.Get<ProductPage>(captcha));
		await bench.EnqueueAsync(Request.Get<ProductPage>(missing));

		await bench.ProcessDueAsync();

		Assert.Equal("captcha", (await bench.OnlyRequestAsync(RequestStatus.Pending)).LastError);
		Assert.Equal("soft 404", (await bench.OnlyRequestAsync(RequestStatus.Rejected)).LastError);
		Assert.Empty(await bench.PagesAsync<ProductPage>());
	}

	[Fact]
	public async Task Forbidden_as_rate_limit_waits_and_does_not_use_up_attempts()
	{
		await using var bench = await FetchingBench.CreateAsync(b =>
		{
			b.Options.MaxAttempts = 2;
			b.Options.UseClassifier<DefaultResponseClassifier>().UseClassifier<ForbiddenIsRateLimit>();
		});
		bench.Http.On(Url, Status(HttpStatusCode.Forbidden), Status(HttpStatusCode.Forbidden), Status(HttpStatusCode.Forbidden), Ok());
		await bench.EnqueueAsync(Request.Get<ProductPage>(Url));

		for (var i = 0; i < 3; i++)
		{
			await bench.ProcessDueAsync();
			var blocked = await bench.OnlyRequestAsync(RequestStatus.Pending);
			Assert.Equal((0, i + 1, "403 rate limit"), (blocked.Attempts, blocked.Blocks, blocked.LastError));

			bench.Time.Advance(TimeSpan.FromSeconds(4));
			Assert.Equal(0, await bench.ProcessDueAsync());
			bench.Time.Advance(TimeSpan.FromSeconds(1));
		}

		await bench.ProcessDueAsync();
		Assert.Equal(1, (await bench.CountsAsync()).Done);
	}

	[Fact]
	public async Task Endless_block_ends_after_max_blocked()
	{
		await using var bench = await FetchingBench.CreateAsync(b =>
		{
			b.Options.MaxBlocked = 3;
			b.Options.UseClassifier<DefaultResponseClassifier>().UseClassifier<ForbiddenIsRateLimit>();
		});
		bench.Http.On(Url, Status(HttpStatusCode.Forbidden));
		await bench.EnqueueAsync(Request.Get<ProductPage>(Url));

		for (var i = 0; i < 3; i++)
		{
			await bench.ProcessDueAsync();
			bench.Time.Advance(TimeSpan.FromSeconds(5));
		}

		Assert.Equal("403 rate limit (blocked 3 times)", (await bench.OnlyRequestAsync(RequestStatus.Failed)).LastError);
	}

	[Fact]
	public async Task Own_chain_replaces_the_default_classifier()
	{
		await using var bench = await FetchingBench.CreateAsync(b => b.Options.UseClassifier<ForbiddenIsRateLimit>());
		bench.Http.On(Url, Status(HttpStatusCode.InternalServerError, "<h1>oops</h1>"));
		await bench.EnqueueAsync(Request.Get<ProductPage>(Url));

		await bench.ProcessDueAsync();

		// Without the default classifier nobody objects to the 500: the page is stored as it is.
		Assert.Equal(1, (await bench.CountsAsync()).Done);
		Assert.Single(await bench.PagesAsync<ProductPage>());
	}

	[Fact]
	public async Task Own_chain_without_the_default_still_retries_network_errors()
	{
		await using var bench = await FetchingBench.CreateAsync(b => b.Options.UseClassifier<ForbiddenIsRateLimit>());
		bench.Http.On(Url, Throws(new HttpRequestException("connection reset")), Ok());
		await bench.EnqueueAsync(Request.Get<ProductPage>(Url));

		await bench.ProcessDueAsync();
		Assert.Equal("HttpRequestException: connection reset", (await bench.OnlyRequestAsync(RequestStatus.Pending)).LastError);

		bench.Time.Advance(TimeSpan.FromSeconds(3));
		await bench.ProcessDueAsync();
		Assert.Equal(1, (await bench.CountsAsync()).Done);
	}

	[Fact]
	public async Task Broken_classifier_fails_the_request()
	{
		await using var bench = await FetchingBench.CreateAsync(b => b.Options.UseClassifier<DefaultResponseClassifier>().UseClassifier<Throwing>());
		bench.Http.On(Url, Ok());
		await bench.EnqueueAsync(Request.Get<ProductPage>(Url));

		await bench.ProcessDueAsync();

		Assert.Equal("Classifier Throwing failed: InvalidOperationException: bug", (await bench.OnlyRequestAsync(RequestStatus.Failed)).LastError);
	}

	[Fact]
	public async Task Site_and_request_headers_and_post_body_are_sent()
	{
		await using var bench = await FetchingBench.CreateAsync(b =>
		{
			b.Options.Headers["User-Agent"] = "kumo-test";
			b.Options.Headers["Accept-Language"] = "ru";
		});
		bench.Http.On("https://shop.test/api", Ok("{}"));
		var request = Request.PostJson<ProductPage>("https://shop.test/api", new { Query = "filter" })
			with { Headers = new Dictionary<string, string> { ["Content-Type"] = "application/json", ["Accept-Language"] = "en" } };
		await bench.EnqueueAsync(request);

		await bench.ProcessDueAsync();

		var sent = Assert.Single(bench.Http.Requests);
		Assert.Equal(HttpMethod.Post, sent.Method);
		Assert.Equal("kumo-test", sent.Headers.UserAgent.ToString());
		Assert.Equal("en", sent.Headers.AcceptLanguage.ToString());
		Assert.Equal("""{"query":"filter"}""", Assert.Single(bench.Http.Bodies));
	}

	[Fact]
	public async Task Parent_is_kept_and_loaded_to_the_asked_depth()
	{
		await using var bench = await FetchingBench.CreateAsync();
		bench.Http.On("https://shop.test/laptops", Ok("<h1>Laptops</h1>"));
		bench.Http.On(Url, Ok("<h1>OC90</h1>"));
		await bench.EnqueueAsync(Request.Get<ListingPage>("https://shop.test/laptops"));
		await bench.ProcessDueAsync();
		var listing = Assert.Single(await bench.PagesAsync<ListingPage>());

		await bench.EnqueueAsync(Request.Get<ProductPage>(Url), new EntryRef(PageStage<ListingPage>(bench), listing.Seq));
		await bench.ProcessDueAsync();
		var product = Assert.Single(await bench.PagesAsync<ProductPage>());

		using var withParent = await bench.Loader.LoadAsync(bench.RunId, product, 1, Token);
		using var withoutParent = await bench.Loader.LoadAsync(bench.RunId, product, 0, Token);
		Assert.Equal("Laptops", withParent.ParentAs<ListingPage>()?.Document.Text("h1"));
		Assert.Null(withoutParent.Parent);

		var parent = withParent.ParentAs<ListingPage>()!;
		withParent.Dispose();
		Assert.Throws<ObjectDisposedException>(() => parent.Document);
	}

	[Fact]
	public async Task Lease_eaten_by_a_paused_host_is_given_back_without_using_up_an_attempt()
	{
		await using var bench = await FetchingBench.CreateAsync(b =>
		{
			b.Options.Timeout = TimeSpan.FromSeconds(10);
			b.LimiterOptions.MaxBlockedPause = TimeSpan.FromMinutes(30);
		});
		bench.Http.On(Url, Ok());
		var request = Request.Get<ProductPage>(Url);
		await bench.EnqueueAsync(request);
		bench.Limiter.Report(request, FetchContext.Direct, ResponseVerdict.Blocked("captcha") with { RetryAfter = TimeSpan.FromMinutes(5) });

		await bench.AdvanceUntilAsync(bench.ProcessDueAsync(), TimeSpan.FromSeconds(30));

		var released = await bench.OnlyRequestAsync(RequestStatus.Pending);
		Assert.Equal((0, 0), (released.Attempts, released.Blocks));
		Assert.Equal(0, bench.Http.CallsTo(Url));

		await bench.ProcessDueAsync();
		Assert.Equal(1, (await bench.CountsAsync()).Done);
	}

	private static string PageStage<TPage>(FetchingBench bench) => Kumo.Fetching.PageJournal.StageOf(bench.Types, FetchingBench.Site, typeof(TPage));

	private sealed class CaptchaDetector : IResponseClassifier
	{
		public ResponseVerdict Classify(FetchOutcome outcome)
			=> outcome.Verdict.Kind == ResponseVerdictKind.Accept && Body(outcome).Contains("g-recaptcha", StringComparison.Ordinal)
				? ResponseVerdict.Blocked("captcha")
				: outcome.Verdict;
	}

	private sealed class SoftNotFound : IResponseClassifier
	{
		public ResponseVerdict Classify(FetchOutcome outcome)
			=> outcome.Verdict.Kind == ResponseVerdictKind.Accept && Body(outcome).Contains("Товар не найден", StringComparison.Ordinal)
				? ResponseVerdict.Reject("soft 404")
				: outcome.Verdict;
	}

	private sealed class ForbiddenIsRateLimit : IResponseClassifier
	{
		public ResponseVerdict Classify(FetchOutcome outcome)
			=> outcome.Response?.StatusCode == 403
				? ResponseVerdict.Blocked("403 rate limit") with { RetryAfter = TimeSpan.FromSeconds(5) }
				: outcome.Verdict;
	}

	private sealed class NeverRetry : IRetryStrategy
	{
		public DateTimeOffset? NextAttempt(QueuedRequest request, ResponseVerdict verdict, DateTimeOffset now) => null;
	}

	private sealed class Throwing : IResponseClassifier
	{
		public ResponseVerdict Classify(FetchOutcome outcome) => throw new InvalidOperationException("bug");
	}

	private static string Body(FetchOutcome outcome)
		=> outcome.Response is { } response ? Encoding.UTF8.GetString(response.Body.Span) : "";
}
