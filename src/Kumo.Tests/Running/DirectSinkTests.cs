using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Kumo.Abstractions.Failures;
using Kumo.Abstractions.Http;
using Kumo.Abstractions.Pages;
using Kumo.Abstractions.Processing;
using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;
using Kumo.Failures;
using Kumo.Fetching;
using Kumo.Fetching.Verdicts;
using Kumo.Pipelines;
using Kumo.Running;
using Kumo.Sinks;
using Kumo.Storage.EntityFramework;
using Kumo.Tests.Fetching;
using Kumo.Tests.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static Kumo.Tests.Fetching.FakeHttp;
using ItemLinks = Kumo.Tests.Running.RequestsTests.ItemLinks;
using ItemPage = Kumo.Tests.Running.RequestsTests.ItemPage;
using TitlePage = Kumo.Tests.Running.KumoRunnerTests.TitlePage;

namespace Kumo.Tests.Running;

public sealed class DirectSinkTests : IDisposable
{
	private const string Site = "shop";

	private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(20);

	private readonly string _directory = Path.Combine(Path.GetTempPath(), $"kumo-direct-{Guid.NewGuid():N}");

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	public void Dispose()
	{
		if (Directory.Exists(_directory))
			Directory.Delete(_directory, recursive: true);
	}

	[Fact]
	public async Task Pages_go_from_the_fetcher_into_the_sink_and_their_bodies_are_not_stored()
	{
		var raw = new CountingRawStore();
		await using var provider = await BuildAsync(
			shop => shop.SaveTo(new BodyFilesSink<ItemPage>(_directory, page => $"{page.Meta["sku"]}.html"), o => o.Direct()),
			services => services.AddSingleton<IRawStore>(s => raw.Wrap(ActivatorUtilities.CreateInstance<EfRawStore>(s))));
		var runner = provider.GetRequiredService<IKumoRunner>();

		var run = await runner.RunAsync("test", Token);

		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.Equal("<h1>one</h1>", await File.ReadAllTextAsync(Path.Combine(_directory, "A1.html"), Token));
		Assert.Equal("<h1>two</h1>", await File.ReadAllTextAsync(Path.Combine(_directory, "B2.html"), Token));
		Assert.Equal(1, raw.Puts);
		var entries = await ItemEntriesAsync(provider, run.Id);
		Assert.Equal(2, entries.Count);
		Assert.All(entries, e => Assert.Null(PageJournal.Read(e).RawKey));
		var stats = await runner.GetStatsAsync(run.Id, Token);
		Assert.Equal("BodyFilesSink<ItemPage> 2 written", Assert.Single(stats.Steps, s => s.Role == StageRole.Sink).Line);
	}

	[Fact]
	public async Task A_direct_sink_gets_parents_an_origin_from_the_request_and_one_completion()
	{
		var recorder = new Recorder();
		await using var provider = await BuildAsync(shop => shop.SaveTo(recorder, o => o.Direct().WithParents(1)));

		var run = await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);

		var items = (await provider.GetRequiredService<IKumoStore>().ListRequestsAsync(run.Id, Site, RequestStatus.Done, 10, Token))
			.Where(r => r.Request.PageType == typeof(ItemPage));
		Assert.Equal(items.Select(r => r.Id).Order(), recorder.Pages.Select(p => p.Origin.Seq).Order());
		Assert.All(recorder.Pages, p => Assert.Equal((run.Id, Site, "https://shop.test/list"), (p.Origin.RunId, p.Origin.Stage, p.Parent)));
		Assert.Equal(1, recorder.Completions);
	}

	[Fact]
	public async Task A_failed_write_fetches_the_page_again()
	{
		var http = Shop();
		var recorder = new Recorder(failFirst: "A1");
		await using var provider = await BuildAsync(shop => shop.SaveTo(recorder, o => o.Direct()), http: http);

		var run = await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);

		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.Equal(["A1", "B2"], recorder.Pages.Select(p => p.Sku).Order(StringComparer.Ordinal));
		Assert.Equal(2, http.Requests.Count(r => r.RequestUri!.AbsolutePath == "/item/1"));
		Assert.Empty(await provider.GetRequiredService<IKumoStore>().ListFailuresAsync(run.Id, 10, Token));
	}

	[Fact]
	public async Task A_skipped_write_fails_its_request_and_counts_for_the_sink()
	{
		var handler = new SkipAll();
		var recorder = new Recorder(failAlways: "A1");
		await using var provider = await BuildAsync(
			shop => shop.SaveTo(recorder, o => o.Direct()),
			services => services.AddSingleton<IKumoExceptionHandler>(handler));
		var runner = provider.GetRequiredService<IKumoRunner>();
		var store = provider.GetRequiredService<IKumoStore>();

		var run = await runner.RunAsync("test", Token);

		Assert.Equal(RunStatus.Completed, run.Status);
		var failed = Assert.Single(await store.ListRequestsAsync(run.Id, Site, RequestStatus.Failed, 10, Token));
		Assert.Equal("A1", failed.Request.Meta!["sku"]);
		var failure = Assert.Single(await store.ListFailuresAsync(run.Id, 10, Token));
		Assert.Equal((FailureKind.Entry, FailureAction.Skip, nameof(Recorder), failed.Id), (failure.Kind, failure.Action, failure.Stage, failure.RequestId));
		var seen = Assert.Single(handler.Seen);
		Assert.Equal((FailureKind.Entry, StageRole.Sink, nameof(Recorder)), (seen.Kind, seen.Role, seen.Stage));
		Assert.IsType<IOException>(seen.Exception);
		var stats = await runner.GetStatsAsync(run.Id, Token);
		Assert.Equal("Recorder 1 written", Assert.Single(stats.Steps, s => s.Role == StageRole.Sink).Line);
	}

	[Fact]
	public async Task A_sink_that_keeps_failing_stops_the_run_with_its_exception()
	{
		await using var provider = await BuildAsync(
			shop => shop.SaveTo(new Recorder(failAlways: "A1"), o => o.Direct()),
			services => services.AddSingleton(new DefaultKumoExceptionHandlerOptions { SinkRetries = 1, SinkFirstDelay = TimeSpan.FromMilliseconds(10) }));

		var error = await Assert.ThrowsAsync<IOException>(() => provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token));

		Assert.Equal("disk full", error.Message);
		var store = provider.GetRequiredService<IKumoStore>();
		var run = (await store.ListRunsAsync("test", Token))[0];
		Assert.Equal(RunStatus.Failed, run.Status);
		var failure = Assert.Single(await store.ListFailuresAsync(run.Id, 10, Token));
		Assert.Equal((FailureKind.Entry, FailureAction.Stop, nameof(Recorder)), (failure.Kind, failure.Action, failure.Stage));
	}

	[Fact]
	public async Task Batched_pages_are_written_together_and_committed_with_their_requests()
	{
		var batches = new Batches();
		var http = new FakeHttp().On("https://shop.test/list", Ok("<h1>list</h1>"));
		for (var item = 1; item <= 6; item++)
			http.On($"https://shop.test/item/{item}", Ok($"<h1>{item}</h1>"));

		await using var provider = await BuildAsync(
			shop =>
			{
				shop.Options.Workers = 4;
				shop.SaveTo(batches, o => o.Direct().Batch(3));
			},
			http: http,
			links: false);
		var runner = provider.GetRequiredService<IKumoRunner>();

		var run = await runner.RunAsync("test", Token);

		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.Equal(6, batches.Sizes.Sum());
		Assert.InRange(batches.Sizes.Max(), 2, 3);
		Assert.All(await ItemEntriesAsync(provider, run.Id), e => Assert.Null(PageJournal.Read(e).RawKey));
		Assert.Equal(7, (await provider.GetRequiredService<IKumoStore>().CountAsync(run.Id, Site, Token)).Done);
		Assert.Equal("Batches 6 written", Assert.Single((await runner.GetStatsAsync(run.Id, Token)).Steps, s => s.Role == StageRole.Sink).Line);
	}

	[Fact]
	public async Task A_failed_batch_is_split_so_one_bad_page_alone_is_skipped()
	{
		var recorder = new Recorder(failAlways: "A1");
		await using var provider = await BuildAsync(
			shop => shop.SaveTo(recorder, o => o.Direct().Batch(2)),
			services => services.AddSingleton<IKumoExceptionHandler>(new SkipAll()));
		var store = provider.GetRequiredService<IKumoStore>();

		var run = await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);

		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.Contains("B2", recorder.Pages.Select(p => p.Sku));
		var failed = Assert.Single(await store.ListRequestsAsync(run.Id, Site, RequestStatus.Failed, 10, Token));
		Assert.Equal("A1", failed.Request.Meta!["sku"]);
		var failure = Assert.Single(await store.ListFailuresAsync(run.Id, 10, Token));
		Assert.Equal((FailureKind.Entry, FailureAction.Skip, nameof(Recorder), failed.Id), (failure.Kind, failure.Action, failure.Stage, failure.RequestId));
	}

	[Fact]
	public async Task A_batch_retried_is_fetched_again()
	{
		var http = Shop();
		var recorder = new Recorder(failFirst: "A1");
		await using var provider = await BuildAsync(shop => shop.SaveTo(recorder, o => o.Direct().Batch(2)), http: http);

		var run = await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);

		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.Equal(["A1", "B2"], recorder.Pages.Select(p => p.Sku).Distinct().Order(StringComparer.Ordinal));
		Assert.Equal(2, http.Requests.Count(r => r.RequestUri!.AbsolutePath == "/item/1"));
		Assert.Empty(await provider.GetRequiredService<IKumoStore>().ListFailuresAsync(run.Id, 10, Token));
	}

	[Fact]
	public async Task Writes_go_at_most_parallelism_at_once_each_writer_with_a_sink_of_its_own()
	{
		var gauge = new Gauge();
		var http = new FakeHttp().On("https://shop.test/list", Ok("<h1>list</h1>"));
		for (var item = 1; item <= 6; item++)
			http.On($"https://shop.test/item/{item}", Ok($"<h1>{item}</h1>"));

		await using var provider = await BuildAsync(
			shop =>
			{
				shop.Options.Workers = 4;
				shop.SaveTo<ItemPage, SlowSink>(o => o.Direct().Parallelism(2));
			},
			services => services.AddSingleton(gauge),
			http,
			links: false);

		var run = await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);

		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.Equal((6, 2, 2, 0), (gauge.Written, gauge.Sinks, gauge.Max, gauge.Overlaps));
	}

	[Fact]
	public async Task Reprocessing_leaves_a_direct_sink_out_and_says_so()
	{
		var recorder = new Recorder();
		var logs = new LogCollector();
		await using var provider = await BuildAsync(shop => shop.SaveTo(recorder, o => o.Direct()), services => services.AddLogging(b => b.AddProvider(logs)));
		var runner = provider.GetRequiredService<IKumoRunner>();
		var run = await runner.RunAsync("test", Token);

		var again = await runner.ReprocessAsync(run.Id, cancellationToken: Token);

		Assert.Equal(RunStatus.Completed, again.Status);
		Assert.Equal(2, recorder.Pages.Count);
		Assert.Contains(logs.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("Direct sink Recorder is left out of reprocessing", StringComparison.Ordinal));
		Assert.Contains(logs.Messages, m => m.Contains("Recorder 2 written", StringComparison.Ordinal) && !m.Contains("since it began", StringComparison.Ordinal));
		Assert.Contains(logs.Messages, m => m.Contains("since it began", StringComparison.Ordinal) && m.Contains("Recorder skipped (Direct)", StringComparison.Ordinal));
		await Assert.ThrowsAsync<ArgumentException>(() => runner.ReprocessAsync(run.Id, nameof(Recorder), Token));
	}

	[Fact]
	public async Task A_page_whose_body_was_not_stored_cannot_be_loaded()
	{
		await using var bench = await FetchingBench.CreateAsync();
		var response = new Response
		{
			Request = Request.Get<FetchingBench.ProductPage>("https://shop.test/p/1"),
			Url = new Uri("https://shop.test/p/1"),
			StatusCode = 200,
		};
		var entry = PageJournal.Entry(bench.Types, new RequestSerializer(bench.Types), response, null, null);
		await bench.Store.RunAsync(
			bench.RunId,
			tx => tx.AppendAsync(PageJournal.StageOf(bench.Types, FetchingBench.Site, typeof(FetchingBench.ProductPage)), [entry], Token),
			Token);

		var stored = Assert.Single(await bench.PagesAsync<FetchingBench.ProductPage>());
		var error = await Assert.ThrowsAsync<BodyNotStoredException>(() => bench.Loader.LoadAsync(bench.RunId, stored, 0, Token));

		Assert.Equal((bench.Types.NameOf(typeof(FetchingBench.ProductPage)), 1L), (error.PageType, error.Seq));
	}

	private static async Task<IReadOnlyList<JournalEntry>> ItemEntriesAsync(ServiceProvider provider, Guid runId)
	{
		var stage = PageJournal.StageOf(provider.GetRequiredService<TypeRegistry>(), Site, typeof(ItemPage));
		return await provider.GetRequiredService<IKumoStore>().ReadAsync(runId, stage, 0, 100, Partition.All, Token);
	}

	private static FakeHttp Shop()
		=> new FakeHttp()
			.On("https://shop.test/list", Ok("<h1>list</h1>"))
			.On("https://shop.test/item/1", Ok("<h1>one</h1>"))
			.On("https://shop.test/item/2", Ok("<h1>two</h1>"));

	private static async Task<ServiceProvider> BuildAsync(
		Action<SiteBuilder> sinks,
		Action<IServiceCollection>? services = null,
		FakeHttp? http = null,
		bool links = true)
	{
		http ??= Shop();
		var collection = new ServiceCollection()
			.AddSingleton(new KumoOptions { PollInterval = Poll })
			.AddSingleton(new DomainRateLimiterOptions { MinDelay = TimeSpan.Zero })
			.AddSingleton(new DefaultKumoExceptionHandlerOptions { SinkFirstDelay = TimeSpan.FromMilliseconds(10) });
		services?.Invoke(collection);
		var provider = collection
			.AddKumoSqliteInMemory()
			.AddKumo(k => k.AddPipeline("test", p =>
			{
				var shop = p.Site(Site, s =>
				{
					s.PollInterval = Poll;
					s.SetHttpHandler(() => new Handler(http)).Start<TitlePage>("https://shop.test/list");
				});
				if (links)
					shop.Navigate<ItemLinks>();
				else
					shop.Navigate<SixLinks>();

				sinks(shop);
			}))
			.BuildServiceProvider();

		await provider.MigrateKumoAsync(Token);
		return provider;
	}

	public sealed class SixLinks : IProcessor<TitlePage, Request>
	{
		public async IAsyncEnumerable<Request> ProcessAsync(TitlePage input, [EnumeratorCancellation] CancellationToken cancellationToken)
		{
			for (var item = 1; item <= 6; item++)
				yield return Request.Get<ItemPage>($"/item/{item}");

			await Task.CompletedTask;
		}
	}

	private sealed class Recorder(string? failFirst = null, string? failAlways = null) : ItemSink<ItemPage>
	{
		private readonly ConcurrentQueue<(string Sku, string? Parent, ItemOrigin Origin)> _pages = new();
		private int _failed;
		private int _completions;

		public IReadOnlyList<(string Sku, string? Parent, ItemOrigin Origin)> Pages => [.. _pages];

		public int Completions => _completions;

		public override ValueTask CompleteAsync(SinkCompletion completion, CancellationToken cancellationToken)
		{
			Interlocked.Increment(ref _completions);
			return ValueTask.CompletedTask;
		}

		protected override ValueTask WriteAsync(ItemPage item, ItemOrigin origin, CancellationToken cancellationToken)
		{
			var sku = item.Meta["sku"];
			if (sku == failAlways || (sku == failFirst && Interlocked.Exchange(ref _failed, 1) == 0))
				throw new IOException("disk full");

			_pages.Enqueue((sku, item.Parent?.Url.ToString(), origin));
			return ValueTask.CompletedTask;
		}
	}

	private sealed class Batches : ISink<ItemPage>
	{
		private readonly ConcurrentQueue<int> _sizes = new();

		public IReadOnlyList<int> Sizes => [.. _sizes];

		public ValueTask WriteAsync(IReadOnlyList<SinkItem<ItemPage>> batch, CancellationToken cancellationToken)
		{
			Assert.All(batch, i => Assert.False(i.Item.Body.IsEmpty));
			_sizes.Enqueue(batch.Count);
			return ValueTask.CompletedTask;
		}

		public ValueTask CompleteAsync(SinkCompletion completion, CancellationToken cancellationToken) => ValueTask.CompletedTask;
	}

	public sealed class Gauge
	{
		private int _inFlight;
		private int _max;
		private int _written;
		private int _sinks;
		private int _overlaps;

		public int Max => _max;

		public int Written => _written;

		public int Sinks => _sinks;

		public int Overlaps => _overlaps;

		public void Created() => Interlocked.Increment(ref _sinks);

		public void Overlapped() => Interlocked.Increment(ref _overlaps);

		public void Enter()
		{
			var now = Interlocked.Increment(ref _inFlight);
			int max;
			while (now > (max = Volatile.Read(ref _max)) && Interlocked.CompareExchange(ref _max, now, max) != max)
			{
			}
		}

		public void Leave()
		{
			Interlocked.Decrement(ref _inFlight);
			Interlocked.Increment(ref _written);
		}
	}

	public sealed class SlowSink : ItemSink<ItemPage>
	{
		private readonly Gauge _gauge;
		private int _busy;

		public SlowSink(Gauge gauge)
		{
			_gauge = gauge;
			gauge.Created();
		}

		protected override async ValueTask WriteAsync(ItemPage item, ItemOrigin origin, CancellationToken cancellationToken)
		{
			if (Interlocked.Exchange(ref _busy, 1) == 1)
				_gauge.Overlapped();

			_gauge.Enter();
			await Task.Delay(100, cancellationToken);
			_gauge.Leave();
			Volatile.Write(ref _busy, 0);
		}
	}

	private sealed class SkipAll : IKumoExceptionHandler
	{
		private readonly ConcurrentQueue<KumoFailure> _seen = new();

		public IReadOnlyList<KumoFailure> Seen => [.. _seen];

		public ValueTask<FailureDecision> HandleAsync(KumoFailure failure, CancellationToken cancellationToken)
		{
			_seen.Enqueue(failure);
			return ValueTask.FromResult(FailureDecision.Skip);
		}
	}

	private sealed class CountingRawStore
	{
		private int _puts;

		public int Puts => _puts;

		public IRawStore Wrap(IRawStore inner) => new Counted(inner, this);

		private sealed class Counted(IRawStore inner, CountingRawStore counter) : IRawStore
		{
			public Task<string> PutAsync(Guid runId, ReadOnlyMemory<byte> body, CancellationToken cancellationToken)
			{
				Interlocked.Increment(ref counter._puts);
				return inner.PutAsync(runId, body, cancellationToken);
			}

			public Task<ReadOnlyMemory<byte>> GetAsync(string key, CancellationToken cancellationToken) => inner.GetAsync(key, cancellationToken);

			public Task DeleteRunAsync(Guid runId, CancellationToken cancellationToken) => inner.DeleteRunAsync(runId, cancellationToken);
		}
	}

	private sealed class Handler(HttpMessageHandler inner) : HttpMessageHandler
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
