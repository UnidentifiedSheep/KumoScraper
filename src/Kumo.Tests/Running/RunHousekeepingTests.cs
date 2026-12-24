using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Kumo.Abstractions.Failures;
using Kumo.Abstractions.Processing;
using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;
using Kumo.Fetching;
using Kumo.Pipelines;
using Kumo.Running;
using Kumo.Sinks;
using Kumo.Storage.EntityFramework;
using Kumo.Storage.Sqlite;
using Kumo.Tests.Fetching;
using Kumo.Tests.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static Kumo.Tests.Fetching.FakeHttp;
using Title = Kumo.Tests.Running.KumoRunnerTests.Title;
using TitlePage = Kumo.Tests.Running.KumoRunnerTests.TitlePage;

namespace Kumo.Tests.Running;

public sealed class RunHousekeepingTests
{
	private const string Site = "shop";

	private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(20);

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	[Fact]
	public async Task Runs_are_deleted_only_on_request_and_pinned_ones_stay()
	{
		await using var provider = await BuildAsync(p => Titles(p.KeepLastRuns(2), new TitleSink(), "a"));
		var runner = provider.GetRequiredService<IKumoRunner>();
		var store = provider.GetRequiredService<IKumoStore>();

		var first = await runner.RunAsync("test", Token);
		await runner.PinAsync(first.Id, Token);
		for (var i = 0; i < 3; i++)
			await runner.RunAsync("test", Token);

		Assert.Equal(4, (await store.ListRunsAsync("test", Token)).Count);
		Assert.Equal(1, await runner.CleanupAsync("test", Token));
		var runs = await store.ListRunsAsync("test", Token);
		Assert.Equal(3, runs.Count);
		Assert.Contains(runs, r => r.Id == first.Id && r.Pinned);

		await runner.UnpinAsync(first.Id, Token);
		Assert.Equal(1, await runner.CleanupAsync("test", Token));
		Assert.DoesNotContain(await store.ListRunsAsync("test", Token), r => r.Id == first.Id);
	}

	[Fact]
	public async Task Cleanup_leaves_a_run_that_is_active_in_this_process()
	{
		var sink = new GatedSink();
		await using var provider = await BuildAsync(p => Titles(p.KeepLastRuns(1), sink, "a"));
		var runner = provider.GetRequiredService<IKumoRunner>();
		var store = provider.GetRequiredService<IKumoStore>();
		sink.Gate.SetResult();
		var old = await runner.RunAsync("test", Token);
		await runner.RunAsync("test", Token);

		sink.Gate = new TaskCompletionSource();
		var reprocessing = runner.ReprocessAsync(old.Id, from: nameof(GatedSink), Token);
		await sink.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);

		Assert.Equal(0, await runner.CleanupAsync("test", Token));
		sink.Gate.SetResult();
		var finished = await reprocessing;

		Assert.Equal((old.Id, RunStatus.Completed), (finished.Id, finished.Status));
		Assert.Contains(await store.ListRunsAsync("test", Token), r => r.Id == old.Id);
	}

	[Fact]
	public async Task Stats_count_requests_items_and_failures_and_the_summary_is_logged()
	{
		var logs = new LogCollector();
		var http = new FakeHttp()
			.On("https://shop.test/a", Ok("<h1>a</h1>"))
			.On("https://shop.test/bad", Ok("<h1>bad</h1>"))
			.On("https://shop.test/gone", Status(HttpStatusCode.NotFound));
		await using var provider = await BuildAsync(
			p => p.Site(Site, s => Configure(s, http)
					.Start<TitlePage>("https://shop.test/a")
					.Start<TitlePage>("https://shop.test/bad")
					.Start<TitlePage>("https://shop.test/gone"))
				.Process<KumoRunnerTests.TitleProcessor, Title>()
				.SaveTo(new TitleSink()),
			services => services.AddLogging(b => b.AddProvider(logs)));
		var runner = provider.GetRequiredService<IKumoRunner>();

		var run = await runner.RunAsync("test", Token);
		var stats = await runner.GetStatsAsync(run.Id, Token);

		Assert.Equal(RunStatus.Completed, stats.Status);
		Assert.Equal((2, 1), (stats.Sites[Site].Done, stats.Sites[Site].Rejected));
		var processor = Assert.Single(stats.Steps, s => s.Role == StageRole.Processor);
		Assert.Equal((1L, 2L, 1), (processor.Output!.Value, processor.Read, processor.Skipped));
		var sink = Assert.Single(stats.Steps, s => s.Role == StageRole.Sink);
		Assert.Equal((null, 1L), (sink.Output, sink.Read));
		Assert.Equal(1, stats.Failures);
		Assert.True(stats.Duration > TimeSpan.Zero);
		var reason = Assert.Single(stats.Reasons);
		Assert.Equal((Site, RequestStatus.Rejected, 1), (reason.Site, reason.Status, reason.Count));
		Assert.Contains(logs.Messages, m => m.Contains($"; reasons: rejected {reason.Reason} ×1.", StringComparison.Ordinal));
		Assert.Equal(3, stats.ByPageType[Site][nameof(TitlePage)].Total);
		Assert.Contains(logs.Messages, m => m.Contains($"Run {run.Id} of test: Completed", StringComparison.Ordinal)
			&& m.Contains("requests 2 done, 0 failed, 1 rejected", StringComparison.Ordinal)
			&& m.Contains("TitleProcessor 1, TitleSink 1 written", StringComparison.Ordinal));
	}

	[Theory]
	[InlineData("country restriction (via http://10.0.0.1:8080) (gave up after 2 attempts)", "country restriction")]
	[InlineData("429 (via http://10.0.0.1:8080) (blocked 50 times)", "429")]
	[InlineData("System.TimeoutException: No response\n   at Kumo.Fetching.HttpFetcher.FetchAsync()", "System.TimeoutException: No response")]
	public void Reasons_group_without_the_proxy_the_attempts_and_the_stack(string stored, string told)
		=> Assert.Equal(told, RunStatistics.Normalize(stored));

	[Fact]
	public void A_long_reason_is_cut()
		=> Assert.Equal(new string('x', 99) + "…", RunStatistics.Normalize(new string('x', 300)));

	[Fact]
	public async Task A_long_run_logs_its_progress()
	{
		var logs = new LogCollector();
		var gate = new TaskCompletionSource();
		var http = new FakeHttp()
			.On("https://shop.test/a", Ok("<h1>a</h1>"))
			.On("https://shop.test/b", async (request, token) =>
			{
				await gate.Task.WaitAsync(token);
				return await Ok("<h1>b</h1>")(request, token);
			});
		await using var provider = await BuildAsync(
			p => p.Site(Site, s => Configure(s, http).Start<TitlePage>("https://shop.test/a").Start<TitlePage>("https://shop.test/b"))
				.Select("titles", (TitlePage page) => new Title(page.Title))
				.SaveTo(new TitleSink()),
			services => services.AddLogging(b => b.AddProvider(logs)).AddSingleton(new KumoOptions { PollInterval = Poll, ProgressInterval = Poll * 2 }));

		var run = provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);
		while (!logs.Messages.Any(m => m.Contains($"{Site} 1 done", StringComparison.Ordinal) && m.Contains("rps", StringComparison.Ordinal)))
			await Task.Delay(10, Token);

		gate.SetResult();
		await run;
		Assert.Contains(logs.Messages, m => m.Contains($"{Site} 1 done, 0 ready, 1 leased, 0 failed", StringComparison.Ordinal)
			&& System.Text.RegularExpressions.Regex.IsMatch(m, @"; \d+\.\d rps(, at least [^;]+ left)?;"));

		// The answer time goes into the first line after the answer, whichever that was.
		Assert.Contains(logs.Messages, m => System.Text.RegularExpressions.Regex.IsMatch(m, @"shop\.test \d+ ms"));
	}

	[Fact]
	public async Task A_resume_is_refused_before_it_starts_when_a_step_cannot_read_what_it_would_read_next()
	{
		var sink = new TitleSink();
		await using var provider = await BuildAsync(p => p.Site(Site, s => s.PollInterval = Poll)
			.Select("titles", (TitlePage page) => new Title(page.Title))
			.SaveTo(sink));
		var store = provider.GetRequiredService<IKumoStore>();
		var run = await store.CreateRunAsync("test", Token);
		await AppendTitlesAsync(provider, run.Id, """{"value":5}""");

		var error = await Assert.ThrowsAsync<IncompatibleRunException>(() => provider.GetRequiredService<IKumoRunner>().ResumeAsync(run.Id, cancellationToken: Token));

		Assert.Contains("step 'TitleSink' cannot read entry 1 of titles", Assert.Single(error.Reasons), StringComparison.Ordinal);
		Assert.Equal(RunStatus.Running, (await store.GetRunAsync(run.Id, Token))!.Status);
		Assert.Empty(await store.GetOffsetsAsync(run.Id, nameof(TitleSink), Token));
		Assert.Empty(sink.Items);
	}

	[Fact]
	public async Task Unreadable_record_in_the_middle_stops_the_run_without_moving_past_it()
	{
		var sink = new TitleSink();
		await using var provider = await BuildAsync(p => p.Site(Site, s => s.PollInterval = Poll)
			.Select("titles", (TitlePage page) => new Title(page.Title))
			.SaveTo(sink, o => o.Batch(1)));
		var store = provider.GetRequiredService<IKumoStore>();
		var run = await store.CreateRunAsync("test", Token);

		// Only the first entry to read and the last are probed; one written before Value became a string sits between.
		await AppendTitlesAsync(provider, run.Id, """{"value":"a"}""", """{"value":5}""", """{"value":"c"}""");

		await Assert.ThrowsAsync<JournalFormatException>(() => provider.GetRequiredService<IKumoRunner>().ResumeAsync(run.Id, cancellationToken: Token));

		var failed = await store.GetRunAsync(run.Id, Token);
		Assert.Equal((RunStatus.Failed, true), (failed!.Status, failed.Incompatible));
		Assert.Equal(1, (await store.GetOffsetsAsync(run.Id, nameof(TitleSink), Token))[0]);
		Assert.Equal([new Title("a")], sink.Items);
	}

	private static async Task AppendTitlesAsync(ServiceProvider provider, Guid runId, params string[] payloads)
	{
		var types = provider.GetRequiredService<TypeRegistry>();
		var transaction = await provider.GetRequiredService<IKumoStore>().BeginAsync(runId, Token);
		await using (transaction)
		{
			await transaction.AppendAsync("titles", [.. payloads.Select(p => new NewJournalEntry(types.NameOf(typeof(Title)), Encoding.UTF8.GetBytes(p)))], Token);
			await transaction.CommitAsync(Token);
		}
	}

	private static PipelineStage<Title> Titles(PipelineBuilder pipeline, ISink<Title> sink, string title)
	{
		var http = new FakeHttp().On($"https://shop.test/{title}", Ok($"<h1>{title}</h1>"));
		var titles = pipeline.Site(Site, s => Configure(s, http).Start<TitlePage>($"https://shop.test/{title}"))
			.Select("titles", (TitlePage page) => new Title(page.Title));
		titles.SaveTo(sink);
		return titles;
	}

	private static SiteOptions Configure(SiteOptions site, FakeHttp http)
	{
		site.PollInterval = Poll;
		return site.SetHttpHandler(() => new Shared(http));
	}

	private static async Task<ServiceProvider> BuildAsync(Action<PipelineBuilder> pipeline, Action<IServiceCollection>? extra = null)
	{
		var services = new ServiceCollection()
			.AddSingleton(new KumoOptions { PollInterval = Poll })
			.AddSingleton(new DomainRateLimiterOptions { MinDelay = TimeSpan.Zero })
			.AddKumoSqliteInMemory()
			.AddKumo(k => k.AddPipeline("test", pipeline));
		extra?.Invoke(services);
		var provider = services.BuildServiceProvider();

		await provider.MigrateKumoAsync(Token);
		return provider;
	}

	public sealed class GatedSink : ItemSink<Title>
	{
		public TaskCompletionSource Gate { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

		protected override async ValueTask WriteAsync(Title item, ItemOrigin origin, CancellationToken cancellationToken)
		{
			Entered.TrySetResult();
			await Gate.Task.WaitAsync(cancellationToken);
		}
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
