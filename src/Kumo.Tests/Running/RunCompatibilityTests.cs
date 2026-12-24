using System.Collections.Concurrent;
using Kumo.Abstractions.Processing;
using Kumo.Abstractions.Storage;
using Kumo.Fetching;
using Kumo.Pipelines;
using Kumo.Running;
using Kumo.Sinks;
using Kumo.Tests.Fetching;
using Kumo.Tests.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static Kumo.Tests.Fetching.FakeHttp;
using ItemPage = Kumo.Tests.Running.RequestsTests.ItemPage;
using ListLinks = Kumo.Tests.Running.RequestsTests.ListLinks;
using ListPage = Kumo.Tests.Running.RequestsTests.ListPage;
using Title = Kumo.Tests.Running.KumoRunnerTests.Title;
using TitlePage = Kumo.Tests.Running.KumoRunnerTests.TitlePage;

namespace Kumo.Tests.Running;

public sealed class RunCompatibilityTests
{
	private const string Site = "shop";

	private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(20);

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	[Theory]
	[InlineData(QueueOrder.ChildrenFirst, new[] { 0, 1, 2 })]
	[InlineData(QueueOrder.Fifo, new[] { 0, 0, 0 })]
	public async Task Children_are_queued_one_deeper_than_their_page_unless_the_queue_is_fifo(QueueOrder order, int[] depths)
	{
		var http = new FakeHttp()
			.On("https://shop.test/list/1", Ok("<a class=list href=/list/2></a>"))
			.On("https://shop.test/list/2", Ok("<a class=item href=/item/1></a>"))
			.On("https://shop.test/item/1", Ok("<h1>one</h1>"));
		await using var provider = await BuildAsync(
			http,
			p => p.Site(Site, s => Configure(s, http).Start<ListPage>("https://shop.test/list/1").QueueOrder = order).Navigate<ListLinks>());

		var run = await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);

		var done = await provider.GetRequiredService<IKumoStore>().ListRequestsAsync(run.Id, Site, RequestStatus.Done, 10, Token);
		Assert.Equal(depths, done.OrderBy(r => r.Id).Select(r => r.Depth));
		Assert.Equal(typeof(ItemPage), done.OrderBy(r => r.Id).Last().Request.PageType);
	}

	[Fact]
	public async Task A_resume_is_refused_when_a_step_now_reads_another_journal()
	{
		var http = Titles();
		await using var provider = await BuildAsync(http, p => TitlesPipeline(p, http));
		var store = provider.GetRequiredService<IKumoStore>();
		var run = await store.CreateRunAsync("test", Definition(("titles", "Processor", "shop:OtherPage", typeof(Title).FullName)), Token);
		await store.SetRunStatusAsync(run.Id, RunStatus.Failed, Token);

		var error = await Assert.ThrowsAsync<IncompatibleRunException>(() => provider.GetRequiredService<IKumoRunner>().ResumeAsync(run.Id, cancellationToken: Token));

		Assert.Equal(run.Id, error.RunId);
		Assert.StartsWith("step 'titles' read shop:OtherPage, now shop:", Assert.Single(error.Reasons), StringComparison.Ordinal);
		Assert.Equal(RunStatus.Failed, (await store.GetRunAsync(run.Id, Token))!.Status);
		var completed = await CompletedAsync(store, run.Id);
		await Assert.ThrowsAsync<IncompatibleRunException>(() => provider.GetRequiredService<IKumoRunner>().ReprocessAsync(completed.Id, cancellationToken: Token));
	}

	[Fact]
	public async Task Run_or_resume_leaves_a_run_it_cannot_go_on_with_and_starts_a_new_one()
	{
		var http = Titles();
		var logs = new LogCollector();
		await using var provider = await BuildAsync(http, p => TitlesPipeline(p, http), services => services.AddLogging(b => b.AddProvider(logs)));
		var store = provider.GetRequiredService<IKumoStore>();
		var old = await store.CreateRunAsync("test", Definition(("titles", "Sink", "shop:TitlePage", null)), Token);
		await store.SetRunStatusAsync(old.Id, RunStatus.Cancelled, Token);

		var fresh = await provider.GetRequiredService<IKumoRunner>().RunOrResumeAsync("test", cancellationToken: Token);

		Assert.NotEqual(old.Id, fresh.Id);
		Assert.Equal(RunStatus.Completed, fresh.Status);
		Assert.True((await store.GetRunAsync(old.Id, Token))!.Incompatible);
		Assert.Contains(logs.Entries, e => e.Level == LogLevel.Warning
			&& e.Message.Contains($"run {old.Id} cannot go on", StringComparison.Ordinal)
			&& e.Message.Contains("step 'titles' was a Sink, now a Processor", StringComparison.Ordinal));
	}

	[Fact]
	public async Task A_step_added_since_is_no_reason_to_refuse_and_the_run_keeps_the_new_definition()
	{
		var http = Titles();
		var sink = new TitleSink();
		await using var provider = await BuildAsync(http, p => TitlesPipeline(p, http).SaveTo(sink));
		var store = provider.GetRequiredService<IKumoStore>();
		var run = await store.CreateRunAsync("test", Definition(("titles", "Processor", "shop:" + typeof(TitlePage).FullName, typeof(Title).FullName)), Token);
		await store.SetRunStatusAsync(run.Id, RunStatus.Failed, Token);

		var resumed = await provider.GetRequiredService<IKumoRunner>().ResumeAsync(run.Id, cancellationToken: Token);

		Assert.Equal(RunStatus.Completed, resumed.Status);
		Assert.Equal([new Title("hello")], sink.Items);
		Assert.Contains("\"name\":\"TitleSink\"", (await store.GetRunAsync(run.Id, Token))!.Definition, StringComparison.Ordinal);
	}

	[Fact]
	public async Task A_new_run_keeps_its_definition()
	{
		var http = Titles();
		await using var provider = await BuildAsync(http, p => TitlesPipeline(p, http));

		var run = await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);

		var definition = (await provider.GetRequiredService<IKumoStore>().GetRunAsync(run.Id, Token))!.Definition;
		Assert.Contains("\"name\":\"titles\",\"role\":\"Processor\"", definition, StringComparison.Ordinal);
	}

	private static async Task<RunInfo> CompletedAsync(IKumoStore store, Guid runId)
	{
		await store.SetRunStatusAsync(runId, RunStatus.Completed, Token);
		return (await store.GetRunAsync(runId, Token))!;
	}

	private static string Definition(params (string Name, string Role, string Source, string? Output)[] steps)
		=> System.Text.Json.JsonSerializer.Serialize(
			new { version = 1, sites = new[] { Site }, steps = steps.Select(s => new { name = s.Name, role = s.Role, source = s.Source, output = s.Output }) });

	private static FakeHttp Titles() => new FakeHttp().On("https://shop.test/a", Ok("<h1>hello</h1>"));

	private static PipelineStage<Title> TitlesPipeline(PipelineBuilder pipeline, FakeHttp http)
		=> pipeline.Site(Site, s => Configure(s, http).Start<TitlePage>("https://shop.test/a"))
			.Select("titles", (TitlePage page) => new Title(page.Title));

	private static SiteOptions Configure(SiteOptions site, FakeHttp http)
	{
		site.PollInterval = Poll;
		return site.SetHttpHandler(() => new Shared(http));
	}

	private static async Task<ServiceProvider> BuildAsync(FakeHttp http, Action<PipelineBuilder> pipeline, Action<IServiceCollection>? services = null)
	{
		var collection = new ServiceCollection()
			.AddSingleton(new KumoOptions { PollInterval = Poll })
			.AddSingleton(new DomainRateLimiterOptions { MinDelay = TimeSpan.Zero });
		services?.Invoke(collection);
		var provider = collection
			.AddKumoSqliteInMemory()
			.AddKumo(k => k.AddPipeline("test", pipeline))
			.BuildServiceProvider();

		await provider.MigrateKumoAsync(Token);
		return provider;
	}

	public sealed class TitleSink : ItemSink<Title>
	{
		private readonly ConcurrentQueue<Title> _items = new();

		public IReadOnlyList<Title> Items => [.. _items];

		protected override ValueTask WriteAsync(Title item, ItemOrigin origin, CancellationToken cancellationToken)
		{
			_items.Enqueue(item);
			return ValueTask.CompletedTask;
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
