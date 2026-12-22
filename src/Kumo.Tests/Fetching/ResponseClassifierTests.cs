using Kumo.Abstractions.Http;
using Kumo.Fetching;
using Kumo.Pages.Html;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Kumo.Tests.Fetching;

public sealed class ResponseClassifierTests
{
	private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

	private readonly DefaultResponseClassifier _default = new(new FakeTimeProvider(Now));

	[Theory]
	[InlineData(200, ResponseVerdictKind.Accept)]
	[InlineData(204, ResponseVerdictKind.Accept)]
	[InlineData(429, ResponseVerdictKind.Blocked)]
	[InlineData(408, ResponseVerdictKind.Retry)]
	[InlineData(500, ResponseVerdictKind.Retry)]
	[InlineData(503, ResponseVerdictKind.Retry)]
	[InlineData(404, ResponseVerdictKind.Reject)]
	[InlineData(410, ResponseVerdictKind.Reject)]
	[InlineData(400, ResponseVerdictKind.Fail)]
	[InlineData(401, ResponseVerdictKind.Fail)]
	[InlineData(403, ResponseVerdictKind.Fail)]
	[InlineData(304, ResponseVerdictKind.Fail)]
	public void Default_decides_by_status(int status, ResponseVerdictKind kind)
		=> Assert.Equal(kind, _default.Classify(Outcome(Response(status))).Kind);

	[Theory]
	[InlineData("120", 120)]
	[InlineData("Thu, 01 Jan 2026 00:01:30 GMT", 90)]
	public void Retry_after_as_seconds_or_date(string header, int seconds)
		=> Assert.Equal(TimeSpan.FromSeconds(seconds), _default.Classify(Outcome(Response(503, ("Retry-After", header)))).RetryAfter);

	[Fact]
	public void Errors_retry_except_a_body_over_the_limit()
	{
		Assert.Equal(ResponseVerdictKind.Retry, _default.Classify(Outcome(new HttpRequestException("x"))).Kind);
		Assert.Equal(ResponseVerdictKind.Retry, _default.Classify(Outcome(new TimeoutException("x"))).Kind);
		Assert.Equal(ResponseVerdictKind.Fail, _default.Classify(Outcome(new InvalidDataException("x"))).Kind);
	}

	[Fact]
	public void Inheriting_the_default_changes_the_table()
	{
		var classifier = new ForbiddenIsRetry(new FakeTimeProvider(Now));

		Assert.Equal(ResponseVerdictKind.Retry, classifier.Classify(Outcome(Response(403))).Kind);
		Assert.Equal(ResponseVerdictKind.Fail, classifier.Classify(Outcome(Response(401))).Kind);
	}

	[Fact]
	public void Chain_runs_in_order_and_each_link_sees_the_verdict_so_far()
	{
		IResponseClassifier[] chain = [_default, new Override(ResponseVerdict.Reject("first")), new KeepUnlessAccept()];

		var verdict = ResponseClassifiers.Run(chain, Response(200).Request, Response(200), null);

		Assert.Equal("first", verdict.Reason);
	}

	[Fact]
	public void Error_starts_as_retry_so_a_chain_without_the_default_still_retries()
	{
		var verdict = ResponseClassifiers.Run([new Pass()], Request.Get<TestPage>("https://shop.test/1"), null, new TimeoutException("slow"));

		Assert.Equal(ResponseVerdict.Retry("TimeoutException: slow"), verdict);
	}

	[Fact]
	public void Accepting_an_error_fails_instead_of_looping()
	{
		var verdict = ResponseClassifiers.Run([new Override(ResponseVerdict.Accept)], Request.Get<TestPage>("https://shop.test/1"), null, new TimeoutException("slow"));

		Assert.Equal(ResponseVerdictKind.Fail, verdict.Kind);
		Assert.Contains("TimeoutException: slow", verdict.Reason, StringComparison.Ordinal);
	}

	[Fact]
	public void Without_own_classifiers_the_chain_is_the_default()
	{
		using var services = Services();

		var chain = ResponseClassifiers.Create(services, new SiteOptions("s"));

		Assert.IsType<DefaultResponseClassifier>(Assert.Single(chain));
	}

	[Fact]
	public void Own_classifiers_replace_the_default_in_their_order()
	{
		using var services = Services();
		var site = new SiteOptions("s").UseClassifier<ForbiddenIsRetry>().UseClassifier<KeepUnlessAccept>();

		var chain = ResponseClassifiers.Create(services, site);

		Assert.Equal([typeof(ForbiddenIsRetry), typeof(KeepUnlessAccept)], chain.Select(c => c.GetType()));
	}

	private static ServiceProvider Services()
		=> new ServiceCollection().AddSingleton<TimeProvider>(new FakeTimeProvider(Now)).BuildServiceProvider();

	private static FetchOutcome Outcome(Response response) => new(response.Request, response, null, ResponseVerdict.Accept);

	private static FetchOutcome Outcome(Exception error) => new(Request.Get<TestPage>("https://shop.test/p/1"), null, error, ResponseVerdict.Accept);

	private static Response Response(int status, params (string Name, string Value)[] headers)
	{
		var url = new Uri("https://shop.test/p/1");
		return new Response
		{
			Request = Request.Get<TestPage>(url),
			Url = url,
			StatusCode = status,
			Headers = headers.ToDictionary(h => h.Name, h => h.Value),
		};
	}

	private sealed class ForbiddenIsRetry(TimeProvider time) : DefaultResponseClassifier(time)
	{
		protected override ResponseVerdict OnStatus(Response response)
			=> response.StatusCode == 403 ? ResponseVerdict.Retry("403") : base.OnStatus(response);
	}

	private sealed class Override(ResponseVerdict verdict) : IResponseClassifier
	{
		public ResponseVerdict Classify(FetchOutcome outcome) => verdict;
	}

	private sealed class Pass : IResponseClassifier
	{
		public ResponseVerdict Classify(FetchOutcome outcome) => outcome.Verdict;
	}

	private sealed class KeepUnlessAccept : IResponseClassifier
	{
		public ResponseVerdict Classify(FetchOutcome outcome)
			=> outcome.Verdict.Kind == ResponseVerdictKind.Accept ? ResponseVerdict.Fail("should not happen") : outcome.Verdict;
	}

	private sealed class TestPage : HtmlPage;
}
