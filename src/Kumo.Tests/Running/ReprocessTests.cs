using System.Collections.Concurrent;
using System.Reflection;
using Kumo.Abstractions.Processing;
using Kumo.Abstractions.Storage;
using Kumo.Fetching;
using Kumo.Pipelines;
using Kumo.Running;
using Kumo.Sinks;
using Kumo.Storage.EntityFramework;
using Kumo.Storage.Sqlite;
using Kumo.Tests.Fetching;
using Microsoft.Extensions.DependencyInjection;
using static Kumo.Tests.Fetching.FakeHttp;
using Shout = Kumo.Tests.Running.KumoRunnerTests.Shout;
using Title = Kumo.Tests.Running.KumoRunnerTests.Title;
using TitlePage = Kumo.Tests.Running.KumoRunnerTests.TitlePage;

namespace Kumo.Tests.Running;

public sealed class ReprocessTests : IDisposable
{
	private const string Site = "shop";
	private const string Processor = nameof(KumoRunnerTests.TitleProcessor);

	private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(20);

	private readonly string _database = Path.Combine(Path.GetTempPath(), $"kumo-reprocess-{Guid.NewGuid():N}.db");

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	public void Dispose()
	{
		Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
		foreach (var file in new[] { _database, $"{_database}-wal", $"{_database}-shm" })
			File.Delete(file);
	}

	[Fact]
	public async Task From_a_step_recomputes_it_and_what_follows_without_the_network()
	{
		var http = Pages();
		var sink = new ShoutSink();
		await using var provider = await BuildAsync(p => Titles(p, http).Process<KumoRunnerTests.ShoutProcessor, Shout>().SaveTo(sink));
		var runner = provider.GetRequiredService<IKumoRunner>();
		var store = provider.GetRequiredService<IKumoStore>();
		var run = await runner.RunAsync("test", Token);
		var calls = http.Requests.Count;

		var again = await runner.ReprocessAsync(run.Id, from: Processor, Token);

		Assert.Equal((run.Id, RunStatus.Completed), (again.Id, again.Status));
		Assert.Equal(calls, http.Requests.Count);
		Assert.Equal([new Shout("HELLO"), new Shout("HELLO")], sink.Items);
		Assert.Equal(1, await store.LastSeqAsync(run.Id, Processor, Token));
		Assert.Single(await store.ListFailuresAsync(run.Id, 10, Token));
	}

	[Fact]
	public async Task Step_added_later_catches_up_on_the_stored_pages_and_others_stay_put()
	{
		var http = Pages();
		Guid runId;
		await using (var provider = await BuildAsync(p => Titles(p, http).SaveTo(new TitleSink())))
			runId = (await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token)).Id;

		var calls = http.Requests.Count;
		var added = new ShoutSink();
		await using (var provider = await BuildAsync(p =>
		{
			var titles = Titles(p, http);
			titles.SaveTo(new TitleSink());
			titles.Select("shout", t => new Shout(t.Value.ToUpperInvariant())).SaveTo(added);
		}))
		{
			var run = await provider.GetRequiredService<IKumoRunner>().ReprocessAsync(runId, cancellationToken: Token);

			Assert.Equal(RunStatus.Completed, run.Status);
		}

		Assert.Equal(calls, http.Requests.Count);
		Assert.Equal([new Shout("HELLO")], added.Items);
	}

	[Fact]
	public async Task Only_completed_runs_and_steps_without_requests_can_be_reprocessed()
	{
		var http = Pages();
		await using var provider = await BuildAsync(p =>
		{
			var shop = p.Site(Site, s => Configure(s, http).Start<TitlePage>("https://shop.test/a"));
			shop.Navigate<KumoRunnerTests.ToItem>();
			var titles = shop.Process<KumoRunnerTests.TitleProcessor, Title>();
			titles.SaveTo(new TitleSink());
			p.Site("cards", s => Configure(s, http)).StartFrom(titles, t => Kumo.Abstractions.Http.Request.Get<TitlePage>("https://cards.test/x"));
		});
		var runner = provider.GetRequiredService<IKumoRunner>();
		var store = provider.GetRequiredService<IKumoStore>();

		var unfinished = await store.CreateRunAsync("test", Token);
		await Assert.ThrowsAsync<InvalidOperationException>(() => runner.ReprocessAsync(unfinished.Id, cancellationToken: Token));
		await Assert.ThrowsAsync<ArgumentException>(() => runner.ReprocessAsync(Guid.NewGuid(), cancellationToken: Token));

		var run = await runner.RunAsync("test", Token);
		await Assert.ThrowsAsync<ArgumentException>(() => runner.ReprocessAsync(run.Id, "nope", Token));
		await Assert.ThrowsAsync<ArgumentException>(() => runner.ReprocessAsync(run.Id, nameof(KumoRunnerTests.ToItem), Token));
		await Assert.ThrowsAsync<InvalidOperationException>(() => runner.ReprocessAsync(run.Id, Processor, Token));
		Assert.Equal(RunStatus.Completed, (await runner.ReprocessAsync(run.Id, nameof(TitleSink), Token)).Status);
	}

	[Fact]
	public async Task Run_that_changed_since_it_was_read_is_neither_reset_nor_taken()
	{
		var http = Pages();
		await using var provider = await BuildAsync(
			p => Titles(p, http).SaveTo(new TitleSink()),
			services => services.AddSingleton(s => StaleRunStore.Create(ActivatorUtilities.CreateInstance<EfKumoStore>(s))));
		var runner = provider.GetRequiredService<IKumoRunner>();
		var store = provider.GetRequiredService<IKumoStore>();
		var run = await runner.RunAsync("test", Token);
		await store.SetRunStatusAsync(run.Id, RunStatus.Cancelled, Token);

		var error = await Assert.ThrowsAsync<InvalidOperationException>(() => runner.ReprocessAsync(run.Id, Processor, Token));

		Assert.Contains("changed meanwhile", error.Message, StringComparison.Ordinal);
		Assert.Equal(1, await store.LastSeqAsync(run.Id, Processor, Token));
		Assert.Equal(RunStatus.Cancelled, (await store.ListRunsAsync("test", Token))[0].Status);
		Assert.Equal(RunStatus.Completed, (await runner.ResumeAsync("test", cancellationToken: Token)).Status);
	}

	private static FakeHttp Pages()
		=> new FakeHttp()
			.On("https://shop.test/a", Ok("<h1>hello</h1>"))
			.On("https://shop.test/b", Ok("<h1>bad</h1>"))
			.On("https://shop.test/item", Ok("<h1>item</h1>"))
			.On("https://cards.test/x", Ok("<h1>card</h1>"));

	private static PipelineStage<Title> Titles(PipelineBuilder pipeline, FakeHttp http)
		=> pipeline.Site(Site, s => Configure(s, http).Start<TitlePage>("https://shop.test/a").Start<TitlePage>("https://shop.test/b"))
			.Process<KumoRunnerTests.TitleProcessor, Title>();

	private static SiteOptions Configure(SiteOptions site, FakeHttp http)
	{
		site.PollInterval = Poll;
		return site.SetHttpHandler(() => new Shared(http));
	}

	private async Task<ServiceProvider> BuildAsync(Action<PipelineBuilder> pipeline, Action<IServiceCollection>? extra = null)
	{
		var services = new ServiceCollection()
			.AddSingleton(new KumoOptions { PollInterval = Poll })
			.AddSingleton(new DomainRateLimiterOptions { MinDelay = TimeSpan.Zero })
			.AddKumoSqlite(_database)
			.AddKumo(k => k.AddPipeline("test", pipeline));
		extra?.Invoke(services);
		var provider = services.BuildServiceProvider();

		await provider.MigrateKumoAsync(Token);
		return provider;
	}

	// Reports every run as completed, as a status read just before another process changed it would.
	public class StaleRunStore : DispatchProxy
	{
		private IKumoStore _inner = null!;

		public static IKumoStore Create(IKumoStore inner)
		{
			var store = DispatchProxy.Create<IKumoStore, StaleRunStore>();
			((StaleRunStore)(object)store)._inner = inner;
			return store;
		}

		protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
		{
			ArgumentNullException.ThrowIfNull(targetMethod);

			try
			{
				var result = targetMethod.Invoke(_inner, args);
				return targetMethod.Name == nameof(IKumoStore.GetRunAsync) && result is Task<RunInfo?> run ? Stale(run) : result;
			}
			catch (TargetInvocationException e) when (e.InnerException is not null)
			{
				throw e.InnerException;
			}
		}

		private static async Task<RunInfo?> Stale(Task<RunInfo?> run)
			=> await run is { } info ? info with { Status = RunStatus.Completed } : null;
	}

	public sealed class ShoutSink : ItemSink<Shout>
	{
		private readonly ConcurrentQueue<Shout> _items = new();

		public IReadOnlyList<Shout> Items => [.. _items];

		protected override ValueTask WriteAsync(Shout item, ItemOrigin origin, CancellationToken cancellationToken)
		{
			_items.Enqueue(item);
			return ValueTask.CompletedTask;
		}
	}

	public sealed class TitleSink : ItemSink<Title>
	{
		protected override ValueTask WriteAsync(Title item, ItemOrigin origin, CancellationToken cancellationToken) => ValueTask.CompletedTask;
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
