using System.Collections.Concurrent;
using System.Net;
using System.Runtime.CompilerServices;
using Kumo.Abstractions.Processing;
using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;
using Kumo.Fetching;
using Kumo.Pages.Html;
using Kumo.Pipelines;
using Kumo.Running;
using Kumo.Storage.EntityFramework;
using Kumo.Storage.Sqlite;
using Kumo.Tests.Fetching;
using Microsoft.Extensions.DependencyInjection;
using static Kumo.Tests.Fetching.FakeHttp;

namespace Kumo.Tests.Running;

public sealed class KumoRunnerTests
{
	private const string Site = "shop";

	private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(20);

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	[Fact]
	public async Task Data_flows_from_pages_through_processors_to_the_sink()
	{
		var http = new FakeHttp().On("https://shop.test/a", Ok("<h1>hello</h1>"));
		var sink = new ListSink();
		await using var provider = await BuildAsync(http, p => p.Site(Site, s => Configure(s, http).Start<TitlePage>("https://shop.test/a"))
			.Process<TitleProcessor, Title>()
			.Process<ShoutProcessor, Shout>()
			.SaveTo(sink));

		var run = await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);

		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.Equal([new Shout("HELLO")], sink.Items);
	}

	[Fact]
	public async Task Site_without_steps_completes_and_journals_its_pages()
	{
		var http = new FakeHttp().On("https://shop.test/a", Ok("<h1>hello</h1>"));
		await using var provider = await BuildAsync(http, p => p.Site(Site, s => Configure(s, http).Start<TitlePage>("https://shop.test/a")));

		var run = await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);

		var stage = PageJournal.StageOf(provider.GetRequiredService<TypeRegistry>(), Site, typeof(TitlePage));
		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.Equal(1, await provider.GetRequiredService<IKumoStore>().LastSeqAsync(run.Id, stage, Token));
	}

	[Fact]
	public async Task Broken_entry_is_skipped_and_the_run_completes()
	{
		var http = new FakeHttp()
			.On("https://shop.test/a", Ok("<h1>hello</h1>"))
			.On("https://shop.test/b", Ok("<h1>bad</h1>"));
		var sink = new ListSink();
		await using var provider = await BuildAsync(http, p => p.Site(Site, s => Configure(s, http)
				.Start<TitlePage>("https://shop.test/a")
				.Start<TitlePage>("https://shop.test/b"))
			.Process<TitleProcessor, Title>()
			.Process<ShoutProcessor, Shout>()
			.SaveTo(sink));

		var run = await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);

		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.Equal([new Shout("HELLO")], sink.Items);
	}

	[Fact]
	public async Task Step_that_cannot_be_created_fails_the_run()
	{
		var http = new FakeHttp().On("https://shop.test/a", Ok("<h1>hello</h1>"));
		await using var provider = await BuildAsync(http, p => p.Site(Site, s => Configure(s, http).Start<TitlePage>("https://shop.test/a"))
			.Process<NeedsMissingService, Title>());

		await Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token));

		var run = Assert.Single(await provider.GetRequiredService<IKumoStore>().ListRunsAsync("test", Token));
		Assert.Equal(RunStatus.Failed, run.Status);
	}

	[Fact]
	public async Task Cancelling_cancels_the_run()
	{
		var http = new FakeHttp().On("https://shop.test/a", Hangs());
		await using var provider = await BuildAsync(http, p => p.Site(Site, s => Configure(s, http).Start<TitlePage>("https://shop.test/a")));
		using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
		stop.CancelAfter(TimeSpan.FromMilliseconds(300));

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.GetRequiredService<IKumoRunner>().RunAsync("test", stop.Token));

		var run = Assert.Single(await provider.GetRequiredService<IKumoStore>().ListRunsAsync("test", Token));
		Assert.Equal(RunStatus.Cancelled, run.Status);
	}

	[Fact]
	public async Task What_the_runner_created_is_disposed_and_a_given_sink_is_not()
	{
		var http = new FakeHttp().On("https://shop.test/a", Ok("<h1>hello</h1>"));
		var sink = new ListSink();
		var tracker = new DisposalTracker();
		await using var provider = await BuildAsync(
			http,
			p => p.Site(Site, s => Configure(s, http).Start<TitlePage>("https://shop.test/a"))
				.Process<DisposableTitleProcessor, Title>()
				.Process<ShoutProcessor, Shout>()
				.SaveTo(sink),
			services => services.AddSingleton(tracker));

		await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);

		Assert.Equal(1, tracker.Disposed);
		Assert.False(sink.IsDisposed);
	}

	[Fact]
	public async Task Lambdas_run_like_processors()
	{
		var http = new FakeHttp()
			.On("https://shop.test/a", Ok("<h1>hello</h1>"))
			.On("https://shop.test/b", Ok("<h1>bad</h1>"));
		var sink = new ListSink();
		await using var provider = await BuildAsync(http, p => p.Site(Site, s => Configure(s, http)
				.Start<TitlePage>("https://shop.test/a")
				.Start<TitlePage>("https://shop.test/b"))
			.Select("titles", (TitlePage page) => new Title(page.Title))
			.Where("not-bad", t => t.Value != "bad")
			.Select("shout", (Title t, CancellationToken _) => Task.FromResult(new Shout(t.Value.ToUpperInvariant())))
			.SaveTo(sink));

		var run = await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);

		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.Equal([new Shout("HELLO")], sink.Items);
	}

	[Fact]
	public async Task With_parents_zero_loads_no_parent()
	{
		var http = new FakeHttp()
			.On("https://shop.test/list", Ok("<h1>list</h1>"))
			.On("https://shop.test/item", Ok("<h1>item</h1>"));
		var withParent = new ListSink();
		var withoutParent = new ListSink();
		await using var provider = await BuildAsync(http, p =>
		{
			var shop = p.Site(Site, s => Configure(s, http).Start<TitlePage>("https://shop.test/list"));
			shop.Navigate<ToItem>();
			shop.Select("with", (ItemPage page) => new Shout(page.ParentAs<TitlePage>()?.Title ?? "none"))
				.SaveTo(withParent, o => o.Named("with-sink"));
			shop.Select("without", (ItemPage page) => new Shout(page.ParentAs<TitlePage>()?.Title ?? "none"), o => o.WithParents(0))
				.SaveTo(withoutParent, o => o.Named("without-sink"));
		});

		await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);

		Assert.Equal([new Shout("list")], withParent.Items);
		Assert.Equal([new Shout("none")], withoutParent.Items);
	}

	[Fact]
	public async Task Waiting_step_gets_nothing_until_its_site_is_complete()
	{
		var gate = new TaskCompletionSource();
		var http = Gated(gate);
		var sink = new ListSink();
		await using var provider = await BuildAsync(http, p => p.Site(Site, s => Start(Configure(s, http)))
			.Process<TitleProcessor, Title>()
			.Process<ShoutProcessor, Shout>(o => o.Streaming())
			.SaveTo(sink, o => o.Streaming()));

		var run = provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);
		await Until(() => http.CallsTo("https://shop.test/b") == 1);
		await Task.Delay(Poll * 10, Token);
		Assert.Empty(sink.Items);

		gate.SetResult();
		Assert.Equal(RunStatus.Completed, (await run).Status);
		Assert.Equal([new Shout("A"), new Shout("B")], sink.Items.OrderBy(i => i.Value));
	}

	[Fact]
	public async Task Streaming_step_gets_pages_while_its_site_is_still_fetching()
	{
		var gate = new TaskCompletionSource();
		var http = Gated(gate);
		var sink = new ListSink();
		await using var provider = await BuildAsync(http, p => p.Site(Site, s => Start(Configure(s, http)))
			.Process<TitleProcessor, Title>(o => o.Streaming())
			.Process<ShoutProcessor, Shout>(o => o.Streaming())
			.SaveTo(sink, o => o.Streaming()));

		var run = provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);
		await Until(() => sink.Items.Count == 1);
		Assert.Equal([new Shout("A")], sink.Items);

		gate.SetResult();
		Assert.Equal(RunStatus.Completed, (await run).Status);
		Assert.Equal(2, sink.Items.Count);
	}

	[Fact]
	public async Task Waiting_streaming_waiting_chain_completes()
	{
		var http = new FakeHttp()
			.On("https://shop.test/list", Ok("<h1>list</h1>"))
			.On("https://shop.test/item", Ok("<h1>item</h1>"));
		var sink = new ListSink();
		await using var provider = await BuildAsync(http, p =>
		{
			var shop = p.Site(Site, s => Configure(s, http).Start<TitlePage>("https://shop.test/list"));
			shop.Navigate<ToItem>();
			shop.Select("titles", (ItemPage page) => new Title(page.ParentAs<TitlePage>()!.Title))
				.Process<ShoutProcessor, Shout>(o => o.Streaming())
				.Where("all", _ => true)
				.SaveTo(sink);
		});

		var run = await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);

		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.Equal([new Shout("LIST")], sink.Items);
	}

	[Fact]
	public async Task Site_fetches_what_another_step_links_to_once_per_url()
	{
		var http = new FakeHttp()
			.On("https://shop.test/a", Ok("<h1>x</h1>"))
			.On("https://shop.test/b", Ok("<h1>x</h1>"))
			.On("https://cards.test/x", Ok("<h1>card</h1>"))
			.On("https://cards.test/static", Ok("<h1>static</h1>"));
		var sink = new ListSink();
		await using var provider = await BuildAsync(http, p =>
		{
			var links = p.Site(Site, s => Configure(s, http).Start<TitlePage>("https://shop.test/a").Start<TitlePage>("https://shop.test/b"))
				.Select("links", (TitlePage page) => new Title(page.Title));
			p.Site("cards", s => Configure(s, http).Start<TitlePage>("https://cards.test/static"))
				.StartFrom(links, l => Kumo.Abstractions.Http.Request.Get<TitlePage>($"https://cards.test/{l.Value}"))
				.Select("cards", (TitlePage page) => new Shout(page.Title))
				.SaveTo(sink);
		});

		var run = await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);

		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.Equal([new Shout("card"), new Shout("static")], sink.Items.OrderBy(i => i.Value));
		Assert.Equal(1, http.CallsTo("https://cards.test/x"));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Start_from_waits_for_its_source_unless_streaming(bool streaming)
	{
		var gate = new TaskCompletionSource();
		var http = Gated(gate).On("https://cards.test/a", Ok("<h1>card</h1>")).On("https://cards.test/b", Ok("<h1>card</h1>"));
		await using var provider = await BuildAsync(http, p =>
		{
			var links = p.Site(Site, s => Start(Configure(s, http)))
				.Select("links", (TitlePage page) => new Title(page.Title), o => o.Streaming());
			p.Site("cards", s => Configure(s, http))
				.StartFrom(
					links,
					l => Kumo.Abstractions.Http.Request.Get<TitlePage>($"https://cards.test/{l.Value}"),
					o => { if (streaming) o.Streaming(); });
		});

		var run = provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);
		await Until(() => http.CallsTo("https://shop.test/b") == 1);
		if (streaming)
			await Until(() => http.CallsTo("https://cards.test/a") == 1);
		else
		{
			await Task.Delay(Poll * 10, Token);
			Assert.Equal(0, http.CallsTo("https://cards.test/a"));
		}

		gate.SetResult();
		Assert.Equal(RunStatus.Completed, (await run).Status);
		Assert.Equal(1, http.CallsTo("https://cards.test/b"));
	}

	[Fact]
	public async Task Relative_url_from_start_from_is_skipped()
	{
		var http = new FakeHttp().On("https://shop.test/a", Ok("<h1>x</h1>"));
		await using var provider = await BuildAsync(http, p =>
		{
			var links = p.Site(Site, s => Configure(s, http).Start<TitlePage>("https://shop.test/a"))
				.Select("links", (TitlePage page) => new Title(page.Title));
			p.Site("cards", s => Configure(s, http)).StartFrom(links, _ => Kumo.Abstractions.Http.Request.Get<TitlePage>("/relative"));
		});

		var run = await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);

		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.Single(http.Requests);
	}

	[Fact]
	public async Task Unknown_pipeline_throws()
	{
		await using var provider = await BuildAsync(new FakeHttp(), p => p.Site(Site));

		await Assert.ThrowsAsync<ArgumentException>(() => provider.GetRequiredService<IKumoRunner>().RunAsync("nope", Token));
	}

	private static FakeHttp Gated(TaskCompletionSource gate)
		=> new FakeHttp()
			.On("https://shop.test/a", Ok("<h1>a</h1>"))
			.On("https://shop.test/b", async (request, token) =>
			{
				await gate.Task.WaitAsync(token);
				return await Ok("<h1>b</h1>")(request, token);
			});

	private static SiteOptions Start(SiteOptions site)
		=> site.Start<TitlePage>("https://shop.test/a").Start<TitlePage>("https://shop.test/b");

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
		FakeHttp http,
		Action<PipelineBuilder> pipeline,
		Action<IServiceCollection>? extra = null)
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

	public sealed class TitlePage : HtmlPage
	{
		public string Title => Document.RequiredText("h1");
	}

	public sealed class ItemPage : HtmlPage;

	public sealed class ToItem : IProcessor<TitlePage, Kumo.Abstractions.Http.Request>
	{
		public async IAsyncEnumerable<Kumo.Abstractions.Http.Request> ProcessAsync(
			TitlePage input,
			[EnumeratorCancellation] CancellationToken cancellationToken)
		{
			yield return Kumo.Abstractions.Http.Request.Get<ItemPage>("/item");
			await Task.CompletedTask;
		}
	}

	public sealed record Title(string Value);

	public sealed record Shout(string Value);

	public sealed class TitleProcessor : IProcessor<TitlePage, Title>
	{
		public async IAsyncEnumerable<Title> ProcessAsync(TitlePage input, [EnumeratorCancellation] CancellationToken cancellationToken)
		{
			if (input.Title == "bad")
				throw new InvalidOperationException("a bug in the processor");

			yield return new Title(input.Title);
			await Task.CompletedTask;
		}
	}

	public sealed class ShoutProcessor : IProcessor<Title, Shout>
	{
		public async IAsyncEnumerable<Shout> ProcessAsync(Title input, [EnumeratorCancellation] CancellationToken cancellationToken)
		{
			yield return new Shout(input.Value.ToUpperInvariant());
			await Task.CompletedTask;
		}
	}

	public sealed class NeedsMissingService(IFormatProvider missing) : IProcessor<TitlePage, Title>
	{
		public async IAsyncEnumerable<Title> ProcessAsync(TitlePage input, [EnumeratorCancellation] CancellationToken cancellationToken)
		{
			yield return new Title(missing.ToString()!);
			await Task.CompletedTask;
		}
	}

	public sealed class DisposalTracker
	{
		private int _disposed;

		public int Disposed => _disposed;

		public void Disposing() => Interlocked.Increment(ref _disposed);
	}

	public sealed class DisposableTitleProcessor(DisposalTracker tracker) : IProcessor<TitlePage, Title>, IDisposable
	{
		public async IAsyncEnumerable<Title> ProcessAsync(TitlePage input, [EnumeratorCancellation] CancellationToken cancellationToken)
		{
			yield return new Title(input.Title);
			await Task.CompletedTask;
		}

		public void Dispose() => tracker.Disposing();
	}

	private sealed class ListSink : ISink<Shout>, IDisposable
	{
		private readonly ConcurrentQueue<Shout> _items = new();

		public IReadOnlyList<Shout> Items => [.. _items];

		public bool IsDisposed { get; private set; }

		public void Dispose() => IsDisposed = true;

		public ValueTask WriteAsync(Shout item, CancellationToken cancellationToken)
		{
			_items.Enqueue(item);
			return ValueTask.CompletedTask;
		}
	}

	// The HTTP client factory disposes handlers it rotates out; the fake must survive that.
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
