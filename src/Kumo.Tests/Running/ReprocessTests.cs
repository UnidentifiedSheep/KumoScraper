using System.Collections.Concurrent;
using Kumo.Abstractions.Processing;
using Kumo.Abstractions.Storage;
using Kumo.Fetching;
using Kumo.Pipelines;
using Kumo.Running;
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

	private async Task<ServiceProvider> BuildAsync(Action<PipelineBuilder> pipeline)
	{
		var provider = new ServiceCollection()
			.AddSingleton(new KumoOptions { PollInterval = Poll })
			.AddSingleton(new DomainRateLimiterOptions { MinDelay = TimeSpan.Zero })
			.AddKumoSqlite(_database)
			.AddKumo(k => k.AddPipeline("test", pipeline))
			.BuildServiceProvider();

		await provider.MigrateKumoAsync(Token);
		return provider;
	}

	public sealed class ShoutSink : ISink<Shout>
	{
		private readonly ConcurrentQueue<Shout> _items = new();

		public IReadOnlyList<Shout> Items => [.. _items];

		public ValueTask WriteAsync(Shout item, CancellationToken cancellationToken)
		{
			_items.Enqueue(item);
			return ValueTask.CompletedTask;
		}
	}

	public sealed class TitleSink : ISink<Title>
	{
		public ValueTask WriteAsync(Title item, CancellationToken cancellationToken) => ValueTask.CompletedTask;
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
