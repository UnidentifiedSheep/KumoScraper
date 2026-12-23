using Kumo.Abstractions.Processing;
using Kumo.Abstractions.Storage;
using Kumo.Fetching;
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

public sealed class KumoRetentionServiceTests
{
	private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(20);

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	[Fact]
	public async Task Background_retention_deletes_what_the_pipeline_no_longer_keeps()
	{
		using var host = await BuildAsync(keepLastRuns: 1);
		var runner = host.Services.GetRequiredService<IKumoRunner>();
		var store = host.Services.GetRequiredService<IKumoStore>();
		var first = await runner.RunAsync("test", Token);
		await runner.PinAsync(first.Id, Token);
		for (var i = 0; i < 2; i++)
			await runner.RunAsync("test", Token);

		await host.StartAsync(Token);
		await Until(async () => await store.GetRetentionCheckAsync("test", Token) is not null);
		await host.StopAsync(Token);

		var runs = await store.ListRunsAsync("test", Token);
		Assert.Equal(2, runs.Count);
		Assert.Contains(runs, r => r.Id == first.Id);
	}

	[Fact]
	public async Task Retention_checked_recently_waits_for_its_interval_across_restarts()
	{
		using var host = await BuildAsync(keepLastRuns: 1);
		var runner = host.Services.GetRequiredService<IKumoRunner>();
		var store = host.Services.GetRequiredService<IKumoStore>();
		for (var i = 0; i < 3; i++)
			await runner.RunAsync("test", Token);

		await store.SetRetentionCheckAsync("test", DateTimeOffset.UtcNow, Token);
		await host.StartAsync(Token);
		await Task.Delay(Poll * 10, Token);
		await host.StopAsync(Token);

		Assert.Equal(3, (await store.ListRunsAsync("test", Token)).Count);
	}

	[Fact]
	public async Task Without_retention_the_service_has_nothing_to_do()
	{
		using var host = await BuildAsync(keepLastRuns: null);
		var retention = host.Services.GetServices<IHostedService>().OfType<BackgroundService>().Single(s => s.GetType().Name == "KumoRetentionService");

		await host.StartAsync(Token);

		await retention.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5), Token);
		await host.StopAsync(Token);
	}

	private static async Task<IHost> BuildAsync(int? keepLastRuns)
	{
		var http = new FakeHttp().On("https://shop.test/a", Ok("<h1>a</h1>"));
		var builder = Host.CreateApplicationBuilder();
		builder.Services
			.AddSingleton(new KumoOptions { PollInterval = Poll, RetentionInterval = TimeSpan.FromDays(1) })
			.AddSingleton(new DomainRateLimiterOptions { MinDelay = TimeSpan.Zero })
			.AddKumoSqliteInMemory()
			.AddKumo(k => k.AddPipeline("test", p => (keepLastRuns is { } keep ? p.KeepLastRuns(keep) : p)
				.Site("shop", s =>
				{
					s.PollInterval = Poll;
					s.SetHttpHandler(() => new Shared(http)).Start<TitlePage>("https://shop.test/a");
				})
				.Select("titles", (TitlePage page) => new Title(page.Title))
				.SaveTo(new NullSink())));

		var host = builder.Build();
		await host.Services.MigrateKumoAsync(Token);
		return host;
	}

	private static async Task Until(Func<Task<bool>> condition)
	{
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
		timeout.CancelAfter(TimeSpan.FromSeconds(10));
		while (!await condition())
			await Task.Delay(10, timeout.Token);
	}

	private sealed class NullSink : ItemSink<Title>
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
