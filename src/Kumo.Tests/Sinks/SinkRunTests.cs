using System.Collections.Concurrent;
using Kumo.Abstractions.Failures;
using Kumo.Abstractions.Processing;
using Kumo.Abstractions.Storage;
using Kumo.Failures;
using Kumo.Fetching;
using Kumo.Pipelines;
using Kumo.Running;
using Kumo.Sinks;
using Kumo.Storage.EntityFramework;
using Kumo.Storage.Sqlite;
using Kumo.Tests.Fetching;
using Microsoft.Extensions.DependencyInjection;
using static Kumo.Tests.Fetching.FakeHttp;
using Title = Kumo.Tests.Running.KumoRunnerTests.Title;
using TitlePage = Kumo.Tests.Running.KumoRunnerTests.TitlePage;

namespace Kumo.Tests.Sinks;

public sealed class SinkRunTests : IDisposable
{
	private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(20);

	private readonly string _file = Path.Combine(Path.GetTempPath(), $"kumo-sink-{Guid.NewGuid():N}.jsonl");

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	public void Dispose()
	{
		foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(_file) + "*"))
			File.Delete(file);
	}

	[Fact]
	public async Task Items_come_in_batches_with_one_commit_each()
	{
		var sink = new RecordingSink();
		await using var provider = await BuildAsync(p => Items(p, 250).SaveTo(sink, o => o.Batch(100)));

		var run = await RunAsync(provider);

		Assert.Equal([100, 100, 50], sink.Batches);
		Assert.Equal(250, sink.Keys.Distinct().Count());
		Assert.All(sink.Origins, o => Assert.Equal(("items", run.Id), (o.Stage, o.RunId)));
		Assert.Equal(250, (await provider.GetRequiredService<IKumoStore>().GetOffsetsAsync(run.Id, nameof(RecordingSink), Token))[0]);
	}

	[Fact]
	public async Task A_batch_written_again_comes_with_the_same_keys()
	{
		var sink = new RecordingSink { FailOnce = true };
		await using var provider = await BuildAsync(p => Items(p, 30).SaveTo(sink, o => o.Batch(10)));

		await RunAsync(provider);

		Assert.Equal(40, sink.Keys.Count);
		Assert.Equal(30, sink.Keys.Distinct().Count());
	}

	[Fact]
	public async Task Skipped_batch_is_split_so_only_the_bad_item_is_lost()
	{
		var sink = new RecordingSink { Bad = "7" };
		await using var provider = await BuildAsync(
			p => Items(p, 10).SaveTo(sink, o => o.Batch(10)),
			services => services.AddSingleton<IKumoExceptionHandler>(new SkipEverything()));

		var run = await RunAsync(provider);

		Assert.Equal(9, sink.Items.Count);
		Assert.DoesNotContain("7", sink.Items);
		var failure = Assert.Single(await provider.GetRequiredService<IKumoStore>().ListFailuresAsync(run.Id, 10, Token));
		Assert.Equal((FailureAction.Skip, 7L), (failure.Action, failure.Seq!.Value));
	}

	[Fact]
	public async Task Each_sink_instance_completes_once_when_the_run_ends_well()
	{
		var shared = new RecordingSink();
		var made = new Made();
		await using var provider = await BuildAsync(
			p =>
			{
				var items = Items(p, 10);
				items.SaveTo(shared, o => o.Named("shared").Parallelism(2));
				items.SaveTo<OwnSink>(o => o.Parallelism(2));
			},
			services => services.AddSingleton(made));

		await RunAsync(provider);

		Assert.Equal(1, shared.Completions);
		Assert.Equal([1, 1], made.Sinks.Select(s => s.Completions));
	}

	[Fact]
	public async Task Failed_run_does_not_complete_its_sinks_and_a_failing_completion_is_redone_on_resume()
	{
		var failing = new RecordingSink { Bad = "3" };
		await using (var provider = await BuildAsync(p => Items(p, 5).SaveTo(failing, o => o.Batch(1))))
		{
			await Assert.ThrowsAsync<IOException>(() => RunAsync(provider));
			Assert.Equal(0, failing.Completions);
		}

		var sink = new RecordingSink { FailCompletionOnce = true };
		await using var again = await BuildAsync(p => Items(p, 5).SaveTo(sink));
		await Assert.ThrowsAsync<IOException>(() => RunAsync(again));
		var runner = again.GetRequiredService<IKumoRunner>();

		var resumed = await runner.ResumeAsync("test", cancellationToken: Token);

		Assert.Equal((RunStatus.Completed, 1), (resumed.Status, sink.Completions));
		Assert.Equal(5, sink.Items.Count);
	}

	[Fact]
	public async Task Json_lines_file_appears_whole_when_the_run_ends()
	{
		var sink = new JsonLinesSink<Title>(_file);
		await using var provider = await BuildAsync(p => Items(p, 120).SaveTo(sink, o => o.Batch(50)));

		var run = await RunAsync(provider);

		Assert.Equal(120, (await File.ReadAllLinesAsync(_file, Token)).Length);
		Assert.False(File.Exists(sink.PartOf(run.Id)));
	}

	private static PipelineStage<Title> Items(PipelineBuilder pipeline, int count)
	{
		var http = new FakeHttp().On("https://shop.test/a", Ok("<h1>a</h1>"));
		return pipeline.Site("shop", s =>
			{
				s.PollInterval = Poll;
				s.SetHttpHandler(() => new Shared(http)).Start<TitlePage>("https://shop.test/a");
			})
			.SelectMany("items", (TitlePage _) => Enumerable.Range(1, count).Select(i => new Title(i.ToString(System.Globalization.CultureInfo.InvariantCulture))));
	}

	private static async Task<ServiceProvider> BuildAsync(Action<PipelineBuilder> pipeline, Action<IServiceCollection>? extra = null)
	{
		var services = new ServiceCollection()
			.AddSingleton(new KumoOptions { PollInterval = Poll })
			.AddSingleton(new DomainRateLimiterOptions { MinDelay = TimeSpan.Zero })
			.AddSingleton(new DefaultKumoExceptionHandlerOptions { SinkRetries = 1, SinkFirstDelay = TimeSpan.FromMilliseconds(1) })
			.AddKumoSqliteInMemory()
			.AddKumo(k => k.AddPipeline("test", pipeline));
		extra?.Invoke(services);
		var provider = services.BuildServiceProvider();

		await provider.MigrateKumoAsync(Token);
		return provider;
	}

	private static Task<RunInfo> RunAsync(ServiceProvider provider)
		=> provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token).WaitAsync(TimeSpan.FromSeconds(30), Token);

	public sealed class RecordingSink : ISink<Title>
	{
		private readonly ConcurrentQueue<int> _batches = new();
		private readonly ConcurrentQueue<ItemOrigin> _origins = new();
		private readonly ConcurrentQueue<string> _items = new();
		private int _completions;

		public bool FailOnce { get; set; }

		public bool FailCompletionOnce { get; set; }

		public string? Bad { get; set; }

		public IReadOnlyList<int> Batches => [.. _batches];

		public IReadOnlyList<ItemOrigin> Origins => [.. _origins];

		public IReadOnlyList<string> Keys => [.. _origins.Select(o => o.Key)];

		public IReadOnlyList<string> Items => [.. _items];

		public int Completions => _completions;

		public ValueTask WriteAsync(IReadOnlyList<SinkItem<Title>> batch, CancellationToken cancellationToken)
		{
			if (Bad is { } bad && batch.Any(i => i.Item.Value == bad))
				throw new IOException($"cannot write {bad}");

			_batches.Enqueue(batch.Count);
			foreach (var (item, origin) in batch)
			{
				_origins.Enqueue(origin);
				_items.Enqueue(item.Value);
			}

			if (FailOnce)
			{
				FailOnce = false;
				throw new IOException("written, then failed");
			}

			return ValueTask.CompletedTask;
		}

		public ValueTask CompleteAsync(SinkCompletion completion, CancellationToken cancellationToken)
		{
			if (FailCompletionOnce)
			{
				FailCompletionOnce = false;
				throw new IOException("could not finish");
			}

			Interlocked.Increment(ref _completions);
			return ValueTask.CompletedTask;
		}
	}

	public sealed class Made
	{
		public ConcurrentBag<OwnSink> Sinks { get; } = [];
	}

	public sealed class OwnSink : ItemSink<Title>
	{
		private int _completions;

		public OwnSink(Made made) => made.Sinks.Add(this);

		public int Completions => _completions;

		public override ValueTask CompleteAsync(SinkCompletion completion, CancellationToken cancellationToken)
		{
			Interlocked.Increment(ref _completions);
			return ValueTask.CompletedTask;
		}

		protected override ValueTask WriteAsync(Title item, ItemOrigin origin, CancellationToken cancellationToken) => ValueTask.CompletedTask;
	}

	private sealed class SkipEverything : IKumoExceptionHandler
	{
		public ValueTask<FailureDecision> HandleAsync(KumoFailure failure, CancellationToken cancellationToken)
			=> ValueTask.FromResult(FailureDecision.Skip);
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
