using System.Net;
using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;
using Kumo.Fetching;
using Kumo.Pipelines;
using Kumo.Running;
using Kumo.Tests.Fetching;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using static Kumo.Tests.Fetching.FakeHttp;
using ItemLinks = Kumo.Tests.Running.RequestsTests.ItemLinks;
using ItemPage = Kumo.Tests.Running.RequestsTests.ItemPage;
using ListPage = Kumo.Tests.Running.RequestsTests.ListPage;
using TitlePage = Kumo.Tests.Running.KumoRunnerTests.TitlePage;

namespace Kumo.Tests.Running;

public sealed class LaunchTests
{
	private const string Site = "shop";

	private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(20);

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	[Fact]
	public async Task Rejected_answers_are_kept_with_body_headers_and_reason_up_to_the_limit()
	{
		var http = new FakeHttp()
			.On("https://shop.test/list", Ok("<h1>list</h1>"))
			.On("https://shop.test/item/1", Status(HttpStatusCode.NotFound))
			.On("https://shop.test/item/2", Status(HttpStatusCode.NotFound));
		await using var provider = await BuildAsync(http, s => s.KeepRejected(r => r.StatusCode == 404, max: 1));
		var runner = provider.GetRequiredService<IKumoRunner>();

		var run = await runner.RunAsync("test", Token);

		var kept = Assert.Single(await runner.ListRejectedResponsesAsync(run.Id, Site, cancellationToken: Token));
		Assert.Equal(404, kept.Response.StatusCode);
		Assert.Equal(typeof(ItemPage), kept.Response.Request.PageType);
		Assert.NotEmpty(kept.Reason);
		Assert.Null(kept.Proxy);
		Assert.Equal(2, (await runner.ListRequestsAsync(run.Id, RequestStatus.Rejected, cancellationToken: Token)).Count);
	}

	[Fact]
	public async Task Requests_of_a_stopped_run_are_requeued_by_choice_and_fetched_on_resume()
	{
		var http = new FakeHttp()
			.On("https://shop.test/list", Ok("<h1>list</h1>"))
			.On("https://shop.test/item/1", Status(HttpStatusCode.NotFound), Ok("<h1>one</h1>"))
			.On("https://shop.test/item/2", Status(HttpStatusCode.NotFound));
		await using var provider = await BuildAsync(http);
		var runner = provider.GetRequiredService<IKumoRunner>();
		var store = provider.GetRequiredService<IKumoStore>();
		var run = await runner.RunAsync("test", Token);

		await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RequeueAsync(run.Id, RequestStatus.Rejected, cancellationToken: Token));
		await store.SetRunStatusAsync(run.Id, RunStatus.Failed, Token);
		var requeued = await runner.RequeueAsync(run.Id, RequestStatus.Rejected, r => r.Request.Meta!["sku"] == "A1", Token);
		var resumed = await runner.ResumeAsync(run.Id, cancellationToken: Token);

		Assert.Equal((1, RunStatus.Completed), (requeued, resumed.Status));
		var rejected = Assert.Single(await runner.ListRequestsAsync(run.Id, RequestStatus.Rejected, Site, cancellationToken: Token));
		Assert.Equal("B2", rejected.Request.Meta!["sku"]);
		Assert.Equal(2, http.CallsTo("https://shop.test/item/1"));
		await Assert.ThrowsAsync<ArgumentException>(() => runner.RequeueAsync(run.Id, RequestStatus.Pending, cancellationToken: Token));
	}

	[Fact]
	public async Task A_new_run_can_start_from_the_rejected_requests_of_another_alone()
	{
		var http = new FakeHttp()
			.On("https://shop.test/list", Ok("<h1>list</h1>"))
			.On("https://shop.test/item/1", Status(HttpStatusCode.NotFound), Ok("<h1>one</h1>"))
			.On("https://shop.test/item/2", Ok("<h1>two</h1>"));
		await using var provider = await BuildAsync(http);
		var runner = provider.GetRequiredService<IKumoRunner>();
		var first = await runner.RunAsync("test", Token);
		var rejected = await runner.ListRequestsAsync(first.Id, RequestStatus.Rejected, cancellationToken: Token);

		var second = await runner.RunAsync("test", new RunOptions().StartWith(rejected), Token);

		Assert.Equal(RunStatus.Completed, second.Status);
		var done = Assert.Single(await runner.ListRequestsAsync(second.Id, RequestStatus.Done, cancellationToken: Token));
		Assert.Equal(("https://shop.test/item/1", "A1"), (done.Request.Url.ToString(), done.Request.Meta!["sku"]));
		Assert.Equal(1, http.CallsTo("https://shop.test/list"));
		await Assert.ThrowsAsync<ArgumentException>(() => runner.RunAsync("test", new RunOptions().StartWith("nowhere", [done.Request]), Token));
	}

	[Fact]
	public async Task Limits_of_a_launch_go_on_top_of_the_sites_own()
	{
		var http = new FakeHttp()
			.On("https://shop.test/list", Ok("<h1>list</h1>"))
			.On("https://shop.test/item/1", Ok("<h1>one</h1>"))
			.On("https://shop.test/item/2", Ok("<h1>two</h1>"));
		await using var provider = await BuildAsync(http);
		var runner = provider.GetRequiredService<IKumoRunner>();

		var trial = await runner.RunAsync("test", new RunOptions().Limit<ItemPage>(1), Token);
		var full = await runner.RunAsync("test", Token);

		Assert.Equal(2, (await provider.GetRequiredService<IKumoStore>().CountAsync(trial.Id, Site, Token)).Total);
		Assert.Equal(3, (await provider.GetRequiredService<IKumoStore>().CountAsync(full.Id, Site, Token)).Total);
		Assert.Throws<ArgumentOutOfRangeException>(() => new RunOptions { MaxRequests = 0 });
	}

	[Fact]
	public void Configuration_goes_over_what_run_on_start_set_in_code()
	{
		var types = TypeRegistry.Create([typeof(ItemPage), typeof(ListPage)]);
		var start = new RunOnStartOptions("shop") { StopApplicationWhenDone = false };
		var configuration = Configuration(new()
		{
			["Kumo:RunOnStart:shop:StopApplicationWhenDone"] = "true",
			["Kumo:RunOnStart:shop:MaxRequests"] = "500",
			["Kumo:RunOnStart:shop:Limits:ItemPage"] = "1000",
			["Kumo:RunOnStart:shop:ReprocessFrom"] = "products",
			["Kumo:RunOnStart:other:MaxRequests"] = "1",
		});

		RunOnStartConfiguration.Apply(start, configuration, types);

		Assert.Equal((true, 500, 1000), (start.StopApplicationWhenDone, start.MaxRequests, start.Limits[typeof(ItemPage)]));
		Assert.Equal((true, "products"), (start.Reprocesses, start.ReprocessFrom));
		Assert.Contains("no page type 'Nothing'", Assert.Throws<InvalidOperationException>(() => RunOnStartConfiguration.Apply(
			new RunOnStartOptions("shop"),
			Configuration(new() { ["Kumo:RunOnStart:shop:Limits:Nothing"] = "1" }),
			types)).Message, StringComparison.Ordinal);
		Assert.Throws<InvalidOperationException>(() => RunOnStartConfiguration.Apply(
			new RunOnStartOptions("shop"),
			Configuration(new() { ["Kumo:RunOnStart:shop:MaxRequests"] = "many" }),
			types));
	}

	private static IConfiguration Configuration(Dictionary<string, string?> values)
		=> new ConfigurationBuilder().AddInMemoryCollection(values).Build();

	private static async Task<ServiceProvider> BuildAsync(FakeHttp http, Action<SiteOptions>? site = null)
	{
		var provider = new ServiceCollection()
			.AddSingleton(new KumoOptions { PollInterval = Poll })
			.AddSingleton(new DomainRateLimiterOptions { MinDelay = TimeSpan.Zero })
			.AddKumoSqliteInMemory()
			.AddKumo(k => k.AddPipeline("test", p => p.Site(Site, s =>
				{
					s.PollInterval = Poll;
					s.SetHttpHandler(() => new Shared(http)).Start<TitlePage>("https://shop.test/list");
					site?.Invoke(s);
				})
				.Navigate<ItemLinks>()))
			.BuildServiceProvider();

		await provider.MigrateKumoAsync(Token);
		return provider;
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
