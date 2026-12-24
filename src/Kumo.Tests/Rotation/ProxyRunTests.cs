using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using Kumo.Abstractions.Http;
using Kumo.Abstractions.Processing;
using Kumo.Abstractions.Serialization;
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
	public async Task An_https_site_is_reached_through_a_tunnel_of_a_guarded_proxy()
	{
		await using var site = new TestTlsSite("secure", "shop.test");
		await using var proxy = new TestProxy("tunnel", "u", "s3cret", site.EndPoint);
		await File.WriteAllTextAsync(_file, $$"""[{ "address": "{{proxy.Address}}", "user": "u", "password": "s3cret" }]""", Token);
		var sink = new TitleSink();
		await using var provider = await BuildAsync(p => p.Site("shop", s =>
			{
				s.PollInterval = Poll;
				s.SetProxies(_file).Start<TitlePage>("https://shop.test/a");
				s.SetHttpHandler(() => new SocketsHttpHandler
				{
					Proxy = new ContextProxy(),
					UseProxy = true,
					SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = (_, certificate, _, _) => site.Trusts(certificate) },
				});
			})
			.Select("titles", (TitlePage page) => new Title(page.Title))
			.SaveTo(sink));

		var run = await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);

		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.Equal([new Title("secure")], sink.Items);
		Assert.Equal("CONNECT shop.test:443 HTTP/1.1", Assert.Single(proxy.Served));
	}

	[Fact]
	public async Task Dead_proxies_stay_out_of_a_run()
	{
		await using var alive = new TestProxy("alive");
		await File.WriteAllTextAsync(_file, $$"""[{ "address": "{{alive.Address}}" }, { "address": "{{ClosedPort()}}" }]""", Token);
		var sink = new TitleSink();
		await using var provider = await BuildAsync(p => p.Site("shop", s => Pages(s.SetProxies(_file).CheckProxies("http://check.test/"), 4))
			.Select("titles", (TitlePage page) => new Title(page.Title))
			.SaveTo(sink));

		var run = await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);

		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.Equal(["alive", "alive", "alive", "alive"], sink.Items.Select(t => t.Value));
		Assert.Contains("GET http://check.test/ HTTP/1.1", alive.Served);
		var stage = PageJournal.StageOf(provider.GetRequiredService<TypeRegistry>(), "shop", typeof(TitlePage));
		var pages = await provider.GetRequiredService<IKumoStore>().ReadAsync(run.Id, stage, 0, 10, Partition.All, Token);
		Assert.All(pages, p => Assert.Equal(alive.Address.GetLeftPart(UriPartial.Authority), PageJournal.Read(p).Proxy));
	}

	[Fact]
	public async Task A_run_whose_proxies_are_all_dead_fails_at_the_start()
	{
		await using var guarded = new TestProxy("guarded", "u", "right");
		await File.WriteAllTextAsync(
			_file,
			$$"""[{ "address": "{{ClosedPort()}}" }, { "address": "{{guarded.Address}}", "user": "u", "password": "wrong" }]""",
			Token);
		await using var provider = await BuildAsync(p => p.Site("shop", s => Pages(s.SetProxies(_file).CheckProxies("http://check.test/", o => o.WaitForLive = TimeSpan.Zero), 1)));

		await Assert.ThrowsAsync<NoLiveProxyException>(() => provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token));

		Assert.Equal(RunStatus.Failed, (await provider.GetRequiredService<IKumoStore>().ListRunsAsync("test", Token))[0].Status);
		Assert.Empty(guarded.Served);
	}

	[Fact]
	public async Task A_run_stops_when_its_last_proxy_dies()
	{
		await File.WriteAllTextAsync(_file, $$"""[{ "address": "{{ClosedPort()}}" }]""", Token);
		await using var provider = await BuildAsync(p => p.Site("shop", s =>
		{
			Pages(s.SetProxies(_file).CheckProxies<AliveOnce>(o => o.WaitForLive = TimeSpan.Zero), 2);
			s.Workers = 1;
		}));

		await Assert.ThrowsAsync<NoLiveProxyException>(() => provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token));

		var run = (await provider.GetRequiredService<IKumoStore>().ListRunsAsync("test", Token))[0];
		Assert.Equal(RunStatus.Failed, run.Status);
	}

	[Fact]
	public async Task An_own_checker_comes_from_di_with_its_site_and_needs_no_url()
	{
		await using var alive = new TestProxy("alive");
		await File.WriteAllTextAsync(_file, $$"""[{ "address": "{{alive.Address}}" }, { "address": "{{ClosedPort()}}" }]""", Token);
		var allowed = new AllowedProxies([alive.Address]);
		var sink = new TitleSink();
		await using var provider = await BuildAsync(
			p => p.Site("shop", s => Pages(s.SetProxies(_file).CheckProxies<ListChecker>(o => o.Concurrency = 1), 2))
				.Select("titles", (TitlePage page) => new Title(page.Title))
				.SaveTo(sink),
			services => services.AddSingleton(allowed));

		var run = await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);

		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.Equal(["alive", "alive"], sink.Items.Select(t => t.Value));
		Assert.Equal(["shop", "shop"], allowed.Sites);
		Assert.DoesNotContain(alive.Served, line => !line.StartsWith("GET http://shop.test/", StringComparison.Ordinal));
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

	private static Uri ClosedPort()
	{
		var listener = new TcpListener(IPAddress.Loopback, 0);
		listener.Start();
		var port = ((IPEndPoint)listener.LocalEndpoint).Port;
		listener.Stop();
		return new Uri($"http://127.0.0.1:{port}");
	}

	private static SiteOptions Pages(SiteOptions site, int count)
	{
		site.PollInterval = Poll;
		for (var i = 1; i <= count; i++)
			site.Start<TitlePage>($"http://shop.test/{i}");

		return site;
	}

	private static async Task<ServiceProvider> BuildAsync(Action<PipelineBuilder> pipeline, Action<IServiceCollection>? services = null)
	{
		var collection = new ServiceCollection();
		services?.Invoke(collection);
		var provider = collection
			.AddSingleton(new KumoOptions { PollInterval = Poll })
			.AddSingleton(new DomainRateLimiterOptions { MinDelay = TimeSpan.Zero })
			.AddKumoSqliteInMemory()
			.AddKumo(k => k.AddPipeline("test", pipeline))
			.BuildServiceProvider();

		await provider.MigrateKumoAsync(Token);
		return provider;
	}

	private sealed class AllowedProxies(Uri[] addresses)
	{
		private readonly ConcurrentQueue<string> _sites = new();

		public IReadOnlyList<string> Sites => [.. _sites];

		public bool Allows(string site, Proxy proxy)
		{
			_sites.Enqueue(site);
			return addresses.Contains(proxy.Address);
		}
	}

	private sealed class ListChecker(SiteOptions site, AllowedProxies allowed) : IProxyChecker
	{
		public ValueTask<bool> IsAliveAsync(Proxy proxy, CancellationToken cancellationToken)
			=> ValueTask.FromResult(allowed.Allows(site.Name, proxy));
	}

	private sealed class AliveOnce : IProxyChecker
	{
		private int _checks;

		public ValueTask<bool> IsAliveAsync(Proxy proxy, CancellationToken cancellationToken)
			=> ValueTask.FromResult(Interlocked.Increment(ref _checks) == 1);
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
