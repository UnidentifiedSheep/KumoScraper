using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Kumo.Abstractions.Http;
using Kumo.Abstractions.Processing;
using Kumo.Abstractions.Storage;
using Kumo.Fetching;
using Kumo.Pages.Html;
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

namespace Kumo.Tests.Running;

public sealed class ParallelismTests
{
	private const string Site = "shop";

	private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(20);

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	[Fact]
	public async Task Workers_run_at_the_same_time_each_with_its_own_processor()
	{
		var meeting = new Meeting(4);
		var sink = new TitleSink();
		await using var provider = await BuildAsync(
			p => p.Site(Site, Pages(8)).Process<MeetingProcessor, Title>(o => o.Parallelism(4)).SaveTo(sink),
			services => services.AddSingleton(meeting));

		var run = await RunAsync(provider);

		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.True(meeting.Met, "four workers never processed at the same time");
		Assert.Equal(4, meeting.Processors);
		Assert.Equal(8, sink.Items.Distinct().Count());
		Assert.Equal(8, sink.Items.Count);
	}

	[Fact]
	public async Task Every_entry_is_processed_once_and_offsets_are_kept_per_worker()
	{
		var sink = new TitleSink();
		await using var provider = await BuildAsync(p => p.Site(Site, Pages(20))
			.Process<KumoRunnerTests.TitleProcessor, Title>(o => o.Parallelism(4))
			.Select("loud", t => new Title(t.Value.ToUpperInvariant()), o => o.Streaming().Parallelism(3))
			.SaveTo(sink));

		var run = await RunAsync(provider);

		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.Equal(Enumerable.Range(1, 20).Select(i => $"P{i}").Order(), sink.Items.Select(t => t.Value).Order());
		var store = provider.GetRequiredService<IKumoStore>();
		Assert.Equal(4, (await store.GetOffsetsAsync(run.Id, nameof(KumoRunnerTests.TitleProcessor), Token)).Count);
		Assert.Equal(3, (await store.GetOffsetsAsync(run.Id, "loud", Token)).Count);
	}

	[Fact]
	public async Task Sinks_made_by_the_runner_are_one_per_worker()
	{
		var made = new SinkCounter();
		await using var provider = await BuildAsync(
			p => p.Site(Site, Pages(6)).Select("titles", (TitlePage page) => new Title(page.Title)).SaveTo<CountingSink>(o => o.Parallelism(3)),
			services => services.AddSingleton(made));

		await RunAsync(provider);

		Assert.Equal(3, made.Instances);
		Assert.Equal(6, made.Writes);
	}

	[Fact]
	public async Task Bad_entry_of_one_worker_does_not_hold_up_the_others()
	{
		var sink = new TitleSink();
		await using var provider = await BuildAsync(p => p.Site(Site, Pages(7, bad: 3))
			.Process<KumoRunnerTests.TitleProcessor, Title>(o => o.Parallelism(3))
			.SaveTo(sink));

		var run = await RunAsync(provider);

		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.Equal(6, sink.Items.Count);
		Assert.Single(await provider.GetRequiredService<IKumoStore>().ListFailuresAsync(run.Id, 10, Token));
	}

	[Fact]
	public async Task Resumed_run_keeps_the_worker_count_it_started_with()
	{
		var sink = new TitleSink();
		await using var provider = await BuildAsync(p => p.Site(Site, Pages(9))
			.Process<KumoRunnerTests.TitleProcessor, Title>(o => o.Parallelism(3))
			.SaveTo(sink));
		var store = provider.GetRequiredService<IKumoStore>();
		var started = await store.CreateRunAsync("test", Token);
		var transaction = await store.BeginAsync(started.Id, Token);
		await using (transaction)
		{
			await transaction.CommitOffsetAsync(nameof(KumoRunnerTests.TitleProcessor), 0, 0, Token);
			await transaction.CommitOffsetAsync(nameof(KumoRunnerTests.TitleProcessor), 1, 0, Token);
			await transaction.CommitAsync(Token);
		}

		var run = await provider.GetRequiredService<IKumoRunner>().ResumeAsync(started.Id, cancellationToken: Token);

		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.Equal(9, sink.Items.Distinct().Count());
		Assert.Equal(9, sink.Items.Count);
		Assert.Equal(2, (await store.GetOffsetsAsync(run.Id, nameof(KumoRunnerTests.TitleProcessor), Token)).Count);
	}

	[Fact]
	public async Task Parallel_navigator_queues_every_link_and_its_site_completes()
	{
		var http = new FakeHttp();
		await using var provider = await BuildAsync(p =>
		{
			var shop = p.Site(Site, s =>
			{
				for (var i = 1; i <= 4; i++)
				{
					http.On($"https://shop.test/P{i}", Ok($"<h1>P{i}</h1>")).On($"https://shop.test/item/P{i}", Ok("<h1>item</h1>"));
					s.Start<TitlePage>($"https://shop.test/P{i}");
				}

				Configure(s, http);
			});
			shop.Navigate<ItemLinks>(o => o.Parallelism(2));
		});

		var run = await RunAsync(provider);

		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.All(Enumerable.Range(1, 4), i => Assert.Equal(1, http.CallsTo($"https://shop.test/item/P{i}")));
	}

	private static Action<SiteOptions> Pages(int count, int? bad = null)
		=> s =>
		{
			var http = new FakeHttp();
			for (var i = 1; i <= count; i++)
			{
				http.On($"https://shop.test/P{i}", Ok(i == bad ? "<h1>bad</h1>" : $"<h1>P{i}</h1>"));
				s.Start<TitlePage>($"https://shop.test/P{i}");
			}

			Configure(s, http);
		};

	private static SiteOptions Configure(SiteOptions site, FakeHttp http)
	{
		site.PollInterval = Poll;
		site.MaxConcurrency = 8;
		return site.SetHttpHandler(() => new Shared(http));
	}

	private static async Task<ServiceProvider> BuildAsync(Action<PipelineBuilder> pipeline, Action<IServiceCollection>? extra = null)
	{
		var services = new ServiceCollection()
			.AddSingleton(new KumoOptions { PollInterval = Poll })
			.AddSingleton(new DomainRateLimiterOptions { MinDelay = TimeSpan.Zero, MaxConcurrencyPerHost = 8 })
			.AddKumoSqliteInMemory()
			.AddKumo(k => k.AddPipeline("test", pipeline));
		extra?.Invoke(services);
		var provider = services.BuildServiceProvider();

		await provider.MigrateKumoAsync(Token);
		return provider;
	}

	private static Task<RunInfo> RunAsync(ServiceProvider provider)
		=> provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token).WaitAsync(TimeSpan.FromSeconds(30), Token);

	// Releases everyone once this many processors are inside at the same time.
	public sealed class Meeting(int size)
	{
		private readonly TaskCompletionSource _met = new(TaskCreationOptions.RunContinuationsAsynchronously);
		private int _inside;
		private int _processors;

		public bool Met => _met.Task.IsCompleted;

		public int Processors => _processors;

		public void Created() => Interlocked.Increment(ref _processors);

		public async Task EnterAsync(CancellationToken cancellationToken)
		{
			if (Interlocked.Increment(ref _inside) >= size)
				_met.TrySetResult();

			try
			{
				await _met.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
			}
			catch (TimeoutException)
			{
			}
			finally
			{
				Interlocked.Decrement(ref _inside);
			}
		}
	}

	public sealed class MeetingProcessor : IProcessor<TitlePage, Title>
	{
		private readonly Meeting _meeting;

		public MeetingProcessor(Meeting meeting)
		{
			_meeting = meeting;
			meeting.Created();
		}

		public async IAsyncEnumerable<Title> ProcessAsync(TitlePage input, [EnumeratorCancellation] CancellationToken cancellationToken)
		{
			await _meeting.EnterAsync(cancellationToken);
			yield return new Title(input.Title);
		}
	}

	public sealed class SinkCounter
	{
		private int _instances;
		private int _writes;

		public int Instances => _instances;

		public int Writes => _writes;

		public void Created() => Interlocked.Increment(ref _instances);

		public void Wrote() => Interlocked.Increment(ref _writes);
	}

	public sealed class CountingSink : ItemSink<Title>
	{
		private readonly SinkCounter _counter;

		public CountingSink(SinkCounter counter)
		{
			_counter = counter;
			counter.Created();
		}

		protected override ValueTask WriteAsync(Title item, ItemOrigin origin, CancellationToken cancellationToken)
		{
			_counter.Wrote();
			return ValueTask.CompletedTask;
		}
	}

	public sealed class ItemLinks : IProcessor<TitlePage, Request>
	{
		public async IAsyncEnumerable<Request> ProcessAsync(TitlePage input, [EnumeratorCancellation] CancellationToken cancellationToken)
		{
			yield return Request.Get<ItemPage>($"/item/{input.Title}");
			await Task.CompletedTask;
		}
	}

	public sealed class ItemPage : HtmlPage;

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
