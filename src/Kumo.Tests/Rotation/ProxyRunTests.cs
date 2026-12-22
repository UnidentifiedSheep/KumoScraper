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
using static Kumo.Tests.Fetching.FakeHttp;
using Title = Kumo.Tests.Running.KumoRunnerTests.Title;
using TitlePage = Kumo.Tests.Running.KumoRunnerTests.TitlePage;

namespace Kumo.Tests.Rotation;

public sealed class ProxyRunTests : IDisposable
{
	private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(20);

	private readonly string _file = Path.Combine(Path.GetTempPath(), $"kumo-proxies-{Guid.NewGuid():N}.json");

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	public void Dispose() => File.Delete(_file);

	[Fact]
	public async Task Requests_go_through_the_proxies_by_turns()
	{
		await using var a = new TestProxy("a");
		await using var b = new TestProxy("b");
		await File.WriteAllTextAsync(_file, $$"""[{ "address": "{{a.Address}}" }, { "address": "{{b.Address}}" }]""", Token);
		var sink = new TitleSink();
		await using var provider = await BuildAsync(p => p.Site("shop", s => Pages(s.SetProxies(_file), 4))
			.Select("titles", (TitlePage page) => new Title(page.Title))
			.SaveTo(sink));

		var run = await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);

		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.Equal((2, 2), (a.Served.Count, b.Served.Count));
		Assert.All(a.Served.Concat(b.Served), line => Assert.StartsWith("GET http://shop.test/", line, StringComparison.Ordinal));
		Assert.Equal(["a", "a", "b", "b"], sink.Items.Select(t => t.Value).Order());
	}

	[Fact]
	public async Task Proxy_credentials_are_sent_when_the_proxy_asks()
	{
		await using var guarded = new TestProxy("guarded", "u", "s3cret");
		await File.WriteAllTextAsync(_file, $$"""[{ "address": "{{guarded.Address}}", "user": "u", "password": "s3cret" }]""", Token);
		var sink = new TitleSink();
		await using var provider = await BuildAsync(p => p.Site("shop", s => Pages(s.SetProxies(_file), 1))
			.Select("titles", (TitlePage page) => new Title(page.Title))
			.SaveTo(sink));

		var run = await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);

		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.Equal([new Title("guarded")], sink.Items);
	}

	[Fact]
	public async Task Missing_proxy_file_fails_the_run_at_once()
	{
		await using var provider = await BuildAsync(p => p.Site("shop", s => Pages(s.SetProxies(_file), 1)));

		await Assert.ThrowsAsync<FileNotFoundException>(() => provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token));

		Assert.Equal(RunStatus.Failed, (await provider.GetRequiredService<IKumoStore>().ListRunsAsync("test", Token))[0].Status);
	}

	[Fact]
	public async Task User_agents_rotate_over_the_requests_of_a_run()
	{
		await File.WriteAllTextAsync(_file, """["agent one", "agent two"]""", Token);
		var http = new FakeHttp();
		await using var provider = await BuildAsync(p => p.Site("shop", s =>
		{
			Pages(s.SetUserAgents(_file), 4);
			for (var i = 1; i <= 4; i++)
				http.On($"http://shop.test/{i}", Ok($"<h1>{i}</h1>"));

			s.SetHttpHandler(() => new Shared(http));
		}));

		await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);

		Assert.Equal(
			["agent one", "agent one", "agent two", "agent two"],
			http.Requests.Select(r => r.Headers.UserAgent.ToString()).Order());
	}

	private static SiteOptions Pages(SiteOptions site, int count)
	{
		site.PollInterval = Poll;
		for (var i = 1; i <= count; i++)
			site.Start<TitlePage>($"http://shop.test/{i}");

		return site;
	}

	private static async Task<ServiceProvider> BuildAsync(Action<PipelineBuilder> pipeline)
	{
		var provider = new ServiceCollection()
			.AddSingleton(new KumoOptions { PollInterval = Poll })
			.AddSingleton(new DomainRateLimiterOptions { MinDelay = TimeSpan.Zero })
			.AddKumoSqliteInMemory()
			.AddKumo(k => k.AddPipeline("test", pipeline))
			.BuildServiceProvider();

		await provider.MigrateKumoAsync(Token);
		return provider;
	}

	private sealed class TitleSink : ItemSink<Title>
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
