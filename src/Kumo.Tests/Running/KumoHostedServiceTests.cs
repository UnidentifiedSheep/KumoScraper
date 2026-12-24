using System.Collections.Concurrent;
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
using Microsoft.Extensions.Hosting;
using static Kumo.Tests.Fetching.FakeHttp;
using Title = Kumo.Tests.Running.KumoRunnerTests.Title;
using TitlePage = Kumo.Tests.Running.KumoRunnerTests.TitlePage;

namespace Kumo.Tests.Running;

public sealed class KumoHostedServiceTests : IDisposable
{
	private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(20);

	private readonly string _database = Path.Combine(Path.GetTempPath(), $"kumo-host-{Guid.NewGuid():N}.db");

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	public void Dispose()
	{
		Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
		foreach (var file in new[] { _database, $"{_database}-wal", $"{_database}-shm" })
			File.Delete(file);
	}

	[Fact]
	public async Task Host_runs_the_pipeline_and_stops_when_asked()
	{
		var http = new FakeHttp().On("https://shop.test/a", Ok("<h1>a</h1>"));
		var sink = new TitleSink();
		using var host = await BuildAsync(http, sink, o => o.StopApplicationWhenDone = true);

		await RunUntilStoppedAsync(host);

		Assert.Equal([new Title("a")], sink.Items);
		Assert.Equal(RunStatus.Completed, (await LatestAsync(host)).Status);
	}

	[Fact]
	public async Task Stopping_when_done_waits_for_every_pipeline_that_runs_on_start()
	{
		var http = new FakeHttp()
			.On("https://shop.test/a", Ok("<h1>a</h1>"))
			.On("https://slow.test/a", async (request, token) =>
			{
				await Task.Delay(300, token);
				return await Ok("<h1>slow</h1>")(request, token);
			});
		var builder = Host.CreateApplicationBuilder();
		builder.Services
			.AddSingleton(new KumoOptions { PollInterval = Poll })
			.AddSingleton(new DomainRateLimiterOptions { MinDelay = TimeSpan.Zero })
			.AddKumoSqlite(_database)
			.AddKumo(k => k
				.AddPipeline("test", p => p.Site("shop", s => Pages(s, http, "https://shop.test/a")))
				.AddPipeline("slow", p => p.Site("slow", s => Pages(s, http, "https://slow.test/a")))
				.RunOnStart("test", o => o.StopApplicationWhenDone = true)
				.RunOnStart("slow"));
		using var host = builder.Build();
		await host.Services.MigrateKumoAsync(Token);

		await RunUntilStoppedAsync(host);

		var store = host.Services.GetRequiredService<IKumoStore>();
		Assert.Equal(RunStatus.Completed, (await store.ListRunsAsync("test", Token))[0].Status);
		Assert.Equal(RunStatus.Completed, (await store.ListRunsAsync("slow", Token))[0].Status);

		static void Pages(SiteOptions site, FakeHttp http, string url)
		{
			site.PollInterval = Poll;
			site.SetHttpHandler(() => new Shared(http)).Start<TitlePage>(url);
		}
	}

	[Fact]
	public async Task A_start_may_reprocess_the_latest_completed_run_instead_of_running()
	{
		var http = new FakeHttp().On("https://shop.test/a", Ok("<h1>a</h1>"));
		var sink = new TitleSink();
		using (var host = await BuildAsync(http, sink, o => o.StopApplicationWhenDone = true))
			await RunUntilStoppedAsync(host);

		using (var host = await BuildAsync(http, sink, o => o.Reprocess("titles").StopApplicationWhenDone = true))
		{
			await RunUntilStoppedAsync(host);

			var runs = await host.Services.GetRequiredService<IKumoStore>().ListRunsAsync("test", Token);
			Assert.Equal(RunStatus.Completed, Assert.Single(runs).Status);
		}

		Assert.Equal([new Title("a"), new Title("a")], sink.Items);
		Assert.Equal(1, http.CallsTo("https://shop.test/a"));
	}

	[Fact]
	public async Task Stopped_host_cancels_the_run_and_the_next_start_resumes_it()
	{
		var gate = new TaskCompletionSource();
		var http = new FakeHttp()
			.On("https://shop.test/a", Ok("<h1>a</h1>"))
			.On("https://shop.test/b", async (request, token) =>
			{
				await gate.Task.WaitAsync(token);
				return await Ok("<h1>b</h1>")(request, token);
			});
		var sink = new TitleSink();

		Guid first;
		using (var host = await BuildAsync(http, sink, o => o.StopApplicationWhenDone = true, "https://shop.test/b"))
		{
			await host.StartAsync(Token);
			await Until(() => sink.Items.Count == 1 && http.CallsTo("https://shop.test/b") == 1);
			await host.StopAsync(Token);

			var run = await LatestAsync(host);
			Assert.Equal(RunStatus.Cancelled, run.Status);
			first = run.Id;
		}

		gate.SetResult();
		using (var host = await BuildAsync(http, sink, o => o.StopApplicationWhenDone = true, "https://shop.test/b"))
		{
			await RunUntilStoppedAsync(host);

			var run = await LatestAsync(host);
			Assert.Equal((first, RunStatus.Completed), (run.Id, run.Status));
		}

		Assert.Equal([new Title("a"), new Title("b")], sink.Items.OrderBy(t => t.Value));
		Assert.Equal(1, http.CallsTo("https://shop.test/a"));
	}

	[Fact]
	public async Task Without_resume_every_start_is_a_new_run()
	{
		var http = new FakeHttp().On("https://shop.test/a", Ok("<h1>a</h1>"));
		var sink = new TitleSink();
		for (var i = 0; i < 2; i++)
		{
			using var host = await BuildAsync(http, sink, o =>
			{
				o.StopApplicationWhenDone = true;
				o.ResumeUnfinished = false;
			});
			await RunUntilStoppedAsync(host);
		}

		Assert.Equal(2, sink.Items.Count);
	}

	[Fact]
	public async Task Failed_run_stops_the_application_with_exit_code_one()
	{
		var http = new FakeHttp().On("https://shop.test/a", Ok("<h1>a</h1>"));
		using var host = await BuildAsync(http, new TitleSink(fails: true), o => o.StopApplicationWhenDone = true);
		try
		{
			await RunUntilStoppedAsync(host);

			Assert.Equal(1, Environment.ExitCode);
			Assert.Equal(RunStatus.Failed, (await LatestAsync(host)).Status);
		}
		finally
		{
			Environment.ExitCode = 0;
		}
	}

	[Fact]
	public async Task Failed_run_is_resumed_but_an_incompatible_one_is_left_for_a_new_run()
	{
		var http = new FakeHttp().On("https://shop.test/a", Ok("<h1>a</h1>"));
		var sink = new TitleSink();
		Guid failed;
		using (var host = await BuildAsync(http, sink, o => o.StopApplicationWhenDone = true))
		{
			var store = host.Services.GetRequiredService<IKumoStore>();
			failed = (await store.CreateRunAsync("test", Token)).Id;
			await store.SetRunStatusAsync(failed, RunStatus.Failed, Token);

			await RunUntilStoppedAsync(host);

			var run = await LatestAsync(host);
			Assert.Equal((failed, RunStatus.Completed), (run.Id, run.Status));
		}

		Guid incompatible;
		using (var host = await BuildAsync(http, sink, o => o.StopApplicationWhenDone = true))
		{
			var store = host.Services.GetRequiredService<IKumoStore>();
			incompatible = (await store.CreateRunAsync("test", Token)).Id;
			await store.SetRunStatusAsync(incompatible, RunStatus.Failed, Token);
			await store.MarkIncompatibleAsync(incompatible, Token);

			await RunUntilStoppedAsync(host);

			var latest = await LatestAsync(host);
			Assert.NotEqual(incompatible, latest.Id);
			Assert.Equal(RunStatus.Completed, latest.Status);
			Assert.Equal(RunStatus.Failed, (await store.GetRunAsync(incompatible, Token))!.Status);
		}
	}

	[Fact]
	public void Run_on_start_names_an_added_pipeline_once()
	{
		// Pipelines are defined when first needed: the host would fail to start.
		using var unknown = new ServiceCollection().AddKumo(k => k.AddPipeline("a", _ => { }).RunOnStart("b")).BuildServiceProvider();
		using var twice = new ServiceCollection().AddKumo(k => k.AddPipeline("a", _ => { }).RunOnStart("a").RunOnStart("a")).BuildServiceProvider();

		Assert.Throws<ArgumentException>(() => unknown.GetRequiredService<RunOnStarts>());
		Assert.Throws<ArgumentException>(() => twice.GetRequiredService<RunOnStarts>());
	}

	private async Task<IHost> BuildAsync(FakeHttp http, TitleSink sink, Action<RunOnStartOptions> start, params string[] more)
	{
		var builder = Host.CreateApplicationBuilder();
		builder.Services
			.AddSingleton(new KumoOptions { PollInterval = Poll })
			.AddSingleton(new DomainRateLimiterOptions { MinDelay = TimeSpan.Zero })
			.AddSingleton(new Kumo.Failures.DefaultKumoExceptionHandlerOptions { SinkRetries = 0 })
			.AddKumoSqlite(_database)
			.AddKumo(k => k
				.AddPipeline("test", p => p.Site("shop", s =>
					{
						s.PollInterval = Poll;
						s.SetHttpHandler(() => new Shared(http)).Start<TitlePage>("https://shop.test/a");
						foreach (var url in more)
							s.Start<TitlePage>(url);
					})
					.Select("titles", (TitlePage page) => new Title(page.Title), o => o.Streaming())
					.SaveTo(sink, o => o.Streaming()))
				.RunOnStart("test", start));

		var host = builder.Build();
		await host.Services.MigrateKumoAsync(Token);
		return host;
	}

	// Unlike RunAsync, keeps the host undisposed for the asserts.
	private static async Task RunUntilStoppedAsync(IHost host)
	{
		await host.StartAsync(Token);
		await host.WaitForShutdownAsync(Token).WaitAsync(TimeSpan.FromSeconds(30), Token);
	}

	private static async Task<RunInfo> LatestAsync(IHost host)
		=> (await host.Services.GetRequiredService<IKumoStore>().ListRunsAsync("test", Token))[0];

	private static async Task Until(Func<bool> condition)
	{
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
		timeout.CancelAfter(TimeSpan.FromSeconds(10));
		while (!condition())
			await Task.Delay(10, timeout.Token);
	}

	public sealed class TitleSink(bool fails = false) : ItemSink<Title>
	{
		private readonly ConcurrentQueue<Title> _items = new();

		public IReadOnlyList<Title> Items => [.. _items];

		protected override ValueTask WriteAsync(Title item, ItemOrigin origin, CancellationToken cancellationToken)
		{
			if (fails)
				throw new IOException("sink down");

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
