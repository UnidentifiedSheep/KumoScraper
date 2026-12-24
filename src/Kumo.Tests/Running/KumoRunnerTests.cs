using System.Collections.Concurrent;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using Kumo.Abstractions.Processing;
using Kumo.Abstractions.Serialization;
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
	public async Task Run_or_resume_goes_on_with_a_cancelled_run_and_starts_anew_after_a_completed_one()
	{
		var http = new FakeHttp().On("https://shop.test/a", Ok("<h1>hello</h1>"));
		await using var provider = await BuildAsync(http, p => p.Site(Site, s => Configure(s, http).Start<TitlePage>("https://shop.test/a")));
		var store = provider.GetRequiredService<IKumoStore>();
		var runner = provider.GetRequiredService<IKumoRunner>();
		var cancelled = await store.CreateRunAsync("test", Token);
		await store.SetRunStatusAsync(cancelled.Id, RunStatus.Cancelled, Token);

		var resumed = await runner.RunOrResumeAsync("test", cancellationToken: Token);
		var fresh = await runner.RunOrResumeAsync("test", cancellationToken: Token);

		Assert.Equal((cancelled.Id, RunStatus.Completed), (resumed.Id, resumed.Status));
		Assert.NotEqual(cancelled.Id, fresh.Id);
		Assert.Null(await store.FindUnfinishedRunAsync("test", Token));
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
	public async Task Cancelled_run_resumes_without_redoing_or_waiting_for_its_leases()
	{
		var gate = new TaskCompletionSource();
		var http = Gated(gate);
		var sink = new ListSink();
		await using var provider = await BuildAsync(http, StreamingTitles(http, sink));
		var runner = provider.GetRequiredService<IKumoRunner>();

		using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
		var first = runner.RunAsync("test", cancel.Token);
		await Until(() => sink.Items.Count == 1 && http.CallsTo("https://shop.test/b") == 1);
		await cancel.CancelAsync();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
		var runId = (await provider.GetRequiredService<IKumoStore>().ListRunsAsync("test", Token))[0].Id;

		gate.SetResult();
		var run = await runner.ResumeAsync(runId, cancellationToken: Token).WaitAsync(TimeSpan.FromSeconds(10), Token);

		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.Equal([new Shout("A"), new Shout("B")], sink.Items.OrderBy(i => i.Value));
		Assert.Equal(1, http.CallsTo("https://shop.test/a"));
	}

	[Fact]
	public async Task Resume_after_a_crash_waits_until_the_dead_process_lease_expires()
	{
		var fetchedAt = DateTimeOffset.MaxValue;
		var http = new FakeHttp().On("https://shop.test/a", (request, token) =>
		{
			fetchedAt = DateTimeOffset.UtcNow;
			return Ok("<h1>a</h1>")(request, token);
		});
		var sink = new ListSink();
		await using var provider = await BuildAsync(http, StreamingTitles(http, sink, "https://shop.test/a"));
		var (runId, leasedUntil) = await CrashedRunAsync(provider, "https://shop.test/a", TimeSpan.FromMilliseconds(500));

		var run = await provider.GetRequiredService<IKumoRunner>().ResumeAsync(runId, cancellationToken: Token);

		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.Equal([new Shout("A")], sink.Items);
		Assert.True(fetchedAt >= leasedUntil, $"fetched at {fetchedAt:O}, lease until {leasedUntil:O}");
	}

	[Fact]
	public async Task Resume_can_release_the_dead_process_leases_at_once()
	{
		var http = new FakeHttp().On("https://shop.test/a", Ok("<h1>a</h1>"));
		var sink = new ListSink();
		await using var provider = await BuildAsync(http, StreamingTitles(http, sink, "https://shop.test/a"));
		var (runId, _) = await CrashedRunAsync(provider, "https://shop.test/a", TimeSpan.FromHours(1));

		var run = await provider.GetRequiredService<IKumoRunner>()
			.ResumeAsync(runId, new ResumeOptions { ReleaseLeases = true }, Token)
			.WaitAsync(TimeSpan.FromSeconds(10), Token);

		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.Equal([new Shout("A")], sink.Items);
	}

	[Fact]
	public async Task Resume_queues_start_requests_the_run_never_got()
	{
		var http = new FakeHttp().On("https://shop.test/a", Ok("<h1>a</h1>"));
		var sink = new ListSink();
		await using var provider = await BuildAsync(http, StreamingTitles(http, sink, "https://shop.test/a"));
		var crashed = await provider.GetRequiredService<IKumoStore>().CreateRunAsync("test", Token);

		var run = await provider.GetRequiredService<IKumoRunner>().ResumeAsync("test", cancellationToken: Token);

		Assert.Equal(crashed.Id, run.Id);
		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.Equal([new Shout("A")], sink.Items);
	}

	[Fact]
	public async Task Completed_unknown_foreign_and_active_runs_do_not_resume()
	{
		var gate = new TaskCompletionSource();
		var http = Gated(gate);
		await using var provider = await BuildAsync(http, StreamingTitles(http, new ListSink()));
		var runner = provider.GetRequiredService<IKumoRunner>();
		var store = provider.GetRequiredService<IKumoStore>();

		await Assert.ThrowsAsync<ArgumentException>(() => runner.ResumeAsync(Guid.NewGuid(), cancellationToken: Token));
		await Assert.ThrowsAsync<InvalidOperationException>(() => runner.ResumeAsync("test", cancellationToken: Token));
		var foreign = await store.CreateRunAsync("ghost", Token);
		await Assert.ThrowsAsync<ArgumentException>(() => runner.ResumeAsync(foreign.Id, cancellationToken: Token));

		var running = runner.RunAsync("test", Token);
		await Until(() => http.CallsTo("https://shop.test/b") == 1);
		var active = (await store.ListRunsAsync("test", Token))[0].Id;
		await Assert.ThrowsAsync<InvalidOperationException>(() => runner.ResumeAsync(active, cancellationToken: Token));

		gate.SetResult();
		var completed = await running;
		await Assert.ThrowsAsync<InvalidOperationException>(() => runner.ResumeAsync(completed.Id, cancellationToken: Token));
		await Assert.ThrowsAsync<InvalidOperationException>(() => runner.ResumeAsync("test", cancellationToken: Token));
	}

	[Fact]
	public async Task Pipeline_defined_by_a_class_runs_and_resumes_by_its_type()
	{
		var http = new FakeHttp().On("https://shop.test/a", Ok("<h1>hello</h1>"));
		var sink = new ListSink();
		var provider = new ServiceCollection()
			.AddSingleton(new KumoOptions { PollInterval = Poll })
			.AddSingleton(new DomainRateLimiterOptions { MinDelay = TimeSpan.Zero })
			.AddKumoSqliteInMemory()
			.AddKumo(k => k.AddPipeline(new ShoutDefinition(http, sink)))
			.BuildServiceProvider();
		await using (provider)
		{
			await provider.MigrateKumoAsync(Token);
			var runner = provider.GetRequiredService<IKumoRunner>();

			var run = await runner.RunAsync<ShoutDefinition>(Token);

			Assert.Equal(("shouts", RunStatus.Completed), (run.Pipeline, run.Status));
			Assert.Equal([new Shout("HELLO")], sink.Items);
			await Assert.ThrowsAsync<InvalidOperationException>(() => runner.ResumeAsync<ShoutDefinition>(cancellationToken: Token));
			Assert.Equal(0, await runner.CleanupAsync<ShoutDefinition>(Token));
		}
	}

	[Fact]
	public async Task Every_run_starts_without_the_cookies_of_the_previous_one()
	{
		var http = new FakeHttp().On("https://shop.test/a", Ok("<h1>a</h1>"));
		SiteOptions? site = null;
		await using var provider = await BuildAsync(http, p => p.Site(Site, s => site = Configure(s, http).Start<TitlePage>("https://shop.test/a")));
		var runner = provider.GetRequiredService<IKumoRunner>();
		site!.CookieContainer.Add(new Cookie("session", "previous-run", "/", "shop.test"));

		await runner.RunAsync("test", Token);

		Assert.Empty(site.CookieContainer.GetCookies(new Uri("https://shop.test/")));
	}

	[Fact]
	public async Task Site_can_start_from_a_post()
	{
		var http = new FakeHttp().On("https://shop.test/api/search", Ok("<h1>found</h1>"));
		var sink = new ListSink();
		var search = Kumo.Abstractions.Http.Request.Post<TitlePage>("https://shop.test/api/search", Encoding.UTF8.GetBytes("""{"page":1}"""), "application/json");
		await using var provider = await BuildAsync(http, p => p.Site(Site, s => Configure(s, http).Start(search))
			.Process<TitleProcessor, Title>()
			.Process<ShoutProcessor, Shout>()
			.SaveTo(sink));

		await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);

		var request = Assert.Single(http.Requests);
		Assert.Equal(HttpMethod.Post, request.Method);
		Assert.Equal(["""{"page":1}"""], http.Bodies);
		Assert.Equal([new Shout("FOUND")], sink.Items);
		Assert.Throws<ArgumentException>(() => new SiteOptions("shop").Start(Kumo.Abstractions.Http.Request.Get<TitlePage>("/relative")));
	}

	[Fact]
	public async Task Unknown_pipeline_throws()
	{
		await using var provider = await BuildAsync(new FakeHttp(), p => p.Site(Site));

		await Assert.ThrowsAsync<ArgumentException>(() => provider.GetRequiredService<IKumoRunner>().RunAsync("nope", Token));
	}

	private static Action<PipelineBuilder> StreamingTitles(FakeHttp http, ListSink sink, params string[] start)
		=> p => p.Site(Site, s =>
			{
				Configure(s, http);
				if (start.Length == 0)
					Start(s);

				foreach (var url in start)
					s.Start<TitlePage>(url);
			})
			.Process<TitleProcessor, Title>(o => o.Streaming())
			.Process<ShoutProcessor, Shout>(o => o.Streaming())
			.SaveTo(sink, o => o.Streaming());

	// As if a process queued the start request, leased it and died.
	private static async Task<(Guid RunId, DateTimeOffset LeasedUntil)> CrashedRunAsync(ServiceProvider provider, string url, TimeSpan lease)
	{
		var store = provider.GetRequiredService<IKumoStore>();
		var run = await store.CreateRunAsync("test", Token);
		var transaction = await store.BeginAsync(run.Id, Token);
		await using (transaction)
		{
			await transaction.EnqueueAsync(Site, [new NewRequest(Kumo.Abstractions.Http.Request.Get<TitlePage>(url))], Token);
			await transaction.CommitAsync(Token);
		}

		var leased = Assert.Single(await store.LeaseAsync(run.Id, Site, 10, lease, Token));
		return (run.Id, leased.LeasedUntil!.Value);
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

	private sealed class ShoutDefinition(FakeHttp http, ListSink sink) : IPipelineDefinition
	{
		public string StableName => "shouts";

		public void Define(PipelineBuilder pipeline)
			=> pipeline.Site(Site, s => Configure(s, http).Start<TitlePage>("https://shop.test/a"))
				.Process<TitleProcessor, Title>()
				.Process<ShoutProcessor, Shout>()
				.SaveTo(sink);
	}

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

	private sealed class ListSink : ItemSink<Shout>, IDisposable
	{
		private readonly ConcurrentQueue<Shout> _items = new();

		public IReadOnlyList<Shout> Items => [.. _items];

		public bool IsDisposed { get; private set; }

		public void Dispose() => IsDisposed = true;

		protected override ValueTask WriteAsync(Shout item, ItemOrigin origin, CancellationToken cancellationToken)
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
