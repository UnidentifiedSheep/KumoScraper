using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using Kumo.Abstractions.Failures;
using Kumo.Abstractions.Http;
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
using TitlePage = Kumo.Tests.Running.KumoRunnerTests.TitlePage;
using Title = Kumo.Tests.Running.KumoRunnerTests.Title;

namespace Kumo.Tests.Running;

public sealed class FailureHandlingTests
{
	private const string Site = "shop";

	private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(20);

	private static readonly DefaultKumoExceptionHandlerOptions Fast = new()
	{
		SinkRetries = 2,
		SinkFirstDelay = TimeSpan.FromMilliseconds(1),
		RequestFirstDelay = TimeSpan.FromMilliseconds(1),
		RequestRetries = 1,
		ReadFirstDelay = TimeSpan.FromMilliseconds(1),
	};

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	[Fact]
	public async Task Skipped_entry_is_recorded()
	{
		var sink = new TitleSink();
		await using var provider = await BuildAsync(p => p.Site(Site, Start("hello", "bad"))
			.Process<KumoRunnerTests.TitleProcessor, Title>()
			.SaveTo(sink));

		var run = await RunAsync(provider);

		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.Equal([new Title("hello")], sink.Items);
		var failure = Assert.Single(await Failures(provider, run.Id));
		Assert.Equal((FailureKind.Entry, FailureAction.Skip, nameof(KumoRunnerTests.TitleProcessor)), (failure.Kind, failure.Action, failure.Stage));
		Assert.NotNull(failure.Seq);
		Assert.Contains("a bug in the processor", failure.Error, StringComparison.Ordinal);
	}

	[Fact]
	public async Task Sink_is_retried_and_writes_once_when_it_recovers()
	{
		var sink = new TitleSink(failures: 2);
		await using var provider = await BuildAsync(p => p.Site(Site, Start("hello")).Select("titles", (TitlePage page) => new Title(page.Title)).SaveTo(sink));

		var run = await RunAsync(provider);

		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.Equal([new Title("hello")], sink.Items);
		Assert.Empty(await Failures(provider, run.Id));
	}

	[Fact]
	public async Task Sink_that_keeps_failing_stops_the_run_with_its_exception()
	{
		var sink = new TitleSink(failures: int.MaxValue);
		await using var provider = await BuildAsync(p => p.Site(Site, Start("hello")).Select("titles", (TitlePage page) => new Title(page.Title)).SaveTo(sink));

		var error = await Assert.ThrowsAsync<IOException>(() => RunAsync(provider));

		Assert.Equal("sink down", error.Message);
		var run = (await provider.GetRequiredService<IKumoStore>().ListRunsAsync("test", Token))[0];
		Assert.Equal(RunStatus.Failed, run.Status);
		var failure = Assert.Single(await Failures(provider, run.Id));
		Assert.Equal((FailureKind.Entry, FailureAction.Stop, nameof(TitleSink)), (failure.Kind, failure.Action, failure.Stage));
		var stats = await provider.GetRequiredService<IKumoRunner>().GetStatsAsync(run.Id, Token);
		Assert.Equal((0, 1), (Assert.Single(stats.Steps, s => s.Role == StageRole.Sink).Skipped, stats.Failures));
	}

	[Fact]
	public async Task Handler_from_di_can_retry_an_entry()
	{
		var sink = new TitleSink();
		var handler = new ScriptedHandler(_ => FailureDecision.Retry(TimeSpan.Zero));
		await using var provider = await BuildAsync(
			p => p.Site(Site, Start("hello")).Process<FlakyProcessor, Title>().SaveTo(sink),
			services => services.AddSingleton(new Flaky(1)).AddSingleton<IKumoExceptionHandler>(handler));

		var run = await RunAsync(provider);

		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.Equal([new Title("hello")], sink.Items);
		var failure = Assert.Single(handler.Seen);
		Assert.Equal((FailureKind.Entry, StageRole.Processor, nameof(FlakyProcessor), 1), (failure.Kind, failure.Role, failure.Stage, failure.Attempt));
		Assert.Equal("test", failure.Pipeline);
		Assert.NotNull(failure.Entry);
	}

	[Fact]
	public async Task Handler_can_stop_the_run()
	{
		await using var provider = await BuildAsync(
			p => p.Site(Site, Start("hello")).Process<FlakyProcessor, Title>().SaveTo(new TitleSink()),
			services => services.AddSingleton(new Flaky(1)).AddSingleton<IKumoExceptionHandler>(new ScriptedHandler(_ => FailureDecision.Stop)));

		var error = await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(provider));

		Assert.Equal("flaky", error.Message);
	}

	[Fact]
	public async Task Handler_that_throws_stops_the_run()
	{
		await using var provider = await BuildAsync(
			p => p.Site(Site, Start("hello")).Process<FlakyProcessor, Title>().SaveTo(new TitleSink()),
			services => services
				.AddSingleton(new Flaky(1))
				.AddSingleton<IKumoExceptionHandler>(new ScriptedHandler(_ => throw new NotSupportedException("handler bug"))));

		await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(provider));

		var run = (await provider.GetRequiredService<IKumoStore>().ListRunsAsync("test", Token))[0];
		Assert.Equal(RunStatus.Failed, run.Status);
	}

	[Fact]
	public async Task Retry_longer_than_a_timer_can_wait_still_lets_the_run_be_cancelled()
	{
		var handler = new ScriptedHandler(_ => FailureDecision.Retry(TimeSpan.FromDays(100)));
		await using var provider = await BuildAsync(
			p => p.Site(Site, Start("bad")).Process<KumoRunnerTests.TitleProcessor, Title>().SaveTo(new TitleSink()),
			services => services.AddSingleton<IKumoExceptionHandler>(handler));
		using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);

		var running = provider.GetRequiredService<IKumoRunner>().RunAsync("test", cancel.Token);
		await Until(() => handler.Seen.Count > 0);
		await cancel.CancelAsync();

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(TimeSpan.FromSeconds(10), Token));
		Assert.Equal(RunStatus.Cancelled, (await provider.GetRequiredService<IKumoStore>().ListRunsAsync("test", Token))[0].Status);
	}

	[Fact]
	public async Task Leases_that_cannot_be_released_on_stop_do_not_keep_the_run_from_its_status()
	{
		var gate = new TaskCompletionSource();
		var http = new FakeHttp().On("https://shop.test/slow", async (request, token) =>
		{
			await gate.Task.WaitAsync(token);
			return await Ok("<h1>slow</h1>")(request, token);
		});
		BreakableStore? store = null;
		await using var provider = await BuildAsync(
			p => p.Site(Site, s => Configure(s, http).Start<TitlePage>("https://shop.test/slow")),
			services => services.AddSingleton(s => (IKumoStore)(store = BreakableStore.Create(ActivatorUtilities.CreateInstance<EfKumoStore>(s)))));
		using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);

		var running = provider.GetRequiredService<IKumoRunner>().RunAsync("test", cancel.Token);
		await Until(() => http.CallsTo("https://shop.test/slow") == 1);
		store!.Transactions = false;
		await cancel.CancelAsync();

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(TimeSpan.FromSeconds(10), Token));
		Assert.Equal(RunStatus.Cancelled, (await store.ListRunsAsync("test", Token))[0].Status);
	}

	[Fact]
	public async Task Failing_request_goes_back_to_the_queue_and_fails_after_its_attempts()
	{
		var http = new FakeHttp().On("https://shop.test/a", Status(HttpStatusCode.ServiceUnavailable));
		await using var provider = await BuildAsync(
			p => p.Site(Site, s => Configure(s, http).SetRetryStrategy<ThrowingStrategy>().Start<TitlePage>("https://shop.test/a")));

		var run = await RunAsync(provider);

		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.Equal(2, http.CallsTo("https://shop.test/a"));
		var store = provider.GetRequiredService<IKumoStore>();
		var request = Assert.Single(await store.ListRequestsAsync(run.Id, Site, RequestStatus.Failed, 10, Token));
		Assert.Equal((1, 1), (request.Attempts, request.Errors));
		var failure = Assert.Single(await Failures(provider, run.Id));
		Assert.Equal((FailureKind.Request, FailureAction.Skip, Site, request.Id), (failure.Kind, failure.Action, failure.Stage, failure.RequestId));
	}

	[Fact]
	public async Task Failing_reads_are_retried()
	{
		var sink = new TitleSink();
		await using var provider = await BuildAsync(
			p => p.Site(Site, Start("hello")).Select("titles", (TitlePage page) => new Title(page.Title)).SaveTo(sink),
			services => services.AddSingleton(s => FlakyStore.Create(ActivatorUtilities.CreateInstance<EfKumoStore>(s), failures: 3)));

		var run = await RunAsync(provider);

		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.Equal([new Title("hello")], sink.Items);
	}

	private static Action<SiteOptions> Start(params string[] titles)
		=> s =>
		{
			var http = new FakeHttp();
			foreach (var title in titles)
			{
				http.On($"https://shop.test/{title}", Ok($"<h1>{title}</h1>"));
				s.Start<TitlePage>($"https://shop.test/{title}");
			}

			Configure(s, http);
		};

	private static async Task Until(Func<bool> condition)
	{
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
		timeout.CancelAfter(TimeSpan.FromSeconds(10));
		while (!condition())
			await Task.Delay(10, timeout.Token);
	}

	private static SiteOptions Configure(SiteOptions site, FakeHttp http)
	{
		site.PollInterval = Poll;
		return site.SetHttpHandler(() => new Shared(http));
	}

	private static async Task<ServiceProvider> BuildAsync(
		Action<PipelineBuilder> pipeline,
		Action<IServiceCollection>? extra = null)
	{
		var services = new ServiceCollection()
			.AddSingleton(new KumoOptions { PollInterval = Poll })
			.AddSingleton(new DomainRateLimiterOptions { MinDelay = TimeSpan.Zero })
			.AddSingleton(Fast)
			.AddKumoSqliteInMemory()
			.AddKumo(k => k.AddPipeline("test", pipeline));
		extra?.Invoke(services);
		var provider = services.BuildServiceProvider();

		await provider.MigrateKumoAsync(Token);
		return provider;
	}

	private static Task<RunInfo> RunAsync(ServiceProvider provider)
		=> provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token).WaitAsync(TimeSpan.FromSeconds(30), Token);

	private static Task<IReadOnlyList<FailureRecord>> Failures(ServiceProvider provider, Guid runId)
		=> provider.GetRequiredService<IKumoStore>().ListFailuresAsync(runId, 100, Token);

	public sealed class Flaky(int failures)
	{
		private int _failures = failures;

		public bool Fails() => Interlocked.Decrement(ref _failures) >= 0;
	}

	public sealed class FlakyProcessor(Flaky flaky) : IProcessor<TitlePage, Title>
	{
		public async IAsyncEnumerable<Title> ProcessAsync(TitlePage input, [EnumeratorCancellation] CancellationToken cancellationToken)
		{
			if (flaky.Fails())
				throw new InvalidOperationException("flaky");

			yield return new Title(input.Title);
			await Task.CompletedTask;
		}
	}

	public sealed class TitleSink(int failures = 0) : ItemSink<Title>
	{
		private readonly ConcurrentQueue<Title> _items = new();
		private int _failures = failures;

		public IReadOnlyList<Title> Items => [.. _items];

		protected override ValueTask WriteAsync(Title item, ItemOrigin origin, CancellationToken cancellationToken)
		{
			if (Interlocked.Decrement(ref _failures) >= 0)
				throw new IOException("sink down");

			_items.Enqueue(item);
			return ValueTask.CompletedTask;
		}
	}

	private sealed class ScriptedHandler(Func<KumoFailure, FailureDecision> decide) : IKumoExceptionHandler
	{
		private readonly ConcurrentQueue<KumoFailure> _seen = new();

		public IReadOnlyList<KumoFailure> Seen => [.. _seen];

		public ValueTask<FailureDecision> HandleAsync(KumoFailure failure, CancellationToken cancellationToken)
		{
			_seen.Enqueue(failure);
			return ValueTask.FromResult(decide(failure));
		}
	}

	public sealed class ThrowingStrategy : IRetryStrategy
	{
		public DateTimeOffset? NextAttempt(QueuedRequest request, ResponseVerdict verdict, DateTimeOffset now)
			=> throw new InvalidOperationException("bug in the strategy");
	}

	// Refuses transactions once told to, as storage does when it goes down.
	public class BreakableStore : DispatchProxy
	{
		private IKumoStore _inner = null!;

		public bool Transactions { get; set; } = true;

		public static BreakableStore Create(IKumoStore inner)
		{
			var store = DispatchProxy.Create<IKumoStore, BreakableStore>();
			var breakable = (BreakableStore)(object)store;
			breakable._inner = inner;
			return breakable;
		}

		public Task<IReadOnlyList<RunInfo>> ListRunsAsync(string pipeline, CancellationToken cancellationToken)
			=> _inner.ListRunsAsync(pipeline, cancellationToken);

		protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
		{
			ArgumentNullException.ThrowIfNull(targetMethod);

			if (targetMethod.Name == nameof(IKumoStore.BeginAsync) && !Transactions)
				return Task.FromException<IKumoTransaction>(new IOException("storage is down"));

			try
			{
				return targetMethod.Invoke(_inner, args);
			}
			catch (TargetInvocationException e) when (e.InnerException is not null)
			{
				throw e.InnerException;
			}
		}
	}

	// Fails the first reads of journals and queues, as storage does when it blinks.
	public class FlakyStore : DispatchProxy
	{
		private IKumoStore _inner = null!;
		private int _reads;
		private int _leases;

		public static IKumoStore Create(IKumoStore inner, int failures)
		{
			var store = DispatchProxy.Create<IKumoStore, FlakyStore>();
			var flaky = (FlakyStore)(object)store;
			flaky._inner = inner;
			flaky._reads = failures;
			flaky._leases = failures;
			return store;
		}

		protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
		{
			ArgumentNullException.ThrowIfNull(targetMethod);

			if (targetMethod.Name == nameof(IKumoStore.ReadAsync) && Interlocked.Decrement(ref _reads) >= 0)
				return Task.FromException<IReadOnlyList<JournalEntry>>(new IOException("storage blinked"));

			if (targetMethod.Name == nameof(IKumoStore.LeaseAsync) && Interlocked.Decrement(ref _leases) >= 0)
				return Task.FromException<IReadOnlyList<QueuedRequest>>(new IOException("storage blinked"));

			try
			{
				return targetMethod.Invoke(_inner, args);
			}
			catch (TargetInvocationException e) when (e.InnerException is not null)
			{
				throw e.InnerException;
			}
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
