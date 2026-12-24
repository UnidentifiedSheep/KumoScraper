using System.Net;
using Kumo.Abstractions.Storage;
using Kumo.Cli;
using Kumo.Fetching;
using Kumo.Running;
using Kumo.Tests.Fetching;
using Microsoft.Extensions.DependencyInjection;
using static Kumo.Tests.Fetching.FakeHttp;
using ItemLinks = Kumo.Tests.Running.RequestsTests.ItemLinks;
using ItemPage = Kumo.Tests.Running.RequestsTests.ItemPage;
using Title = Kumo.Tests.Running.KumoRunnerTests.Title;
using TitlePage = Kumo.Tests.Running.KumoRunnerTests.TitlePage;

namespace Kumo.Tests.Cli;

public sealed class KumoCliTests : IDisposable
{
	private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(20);

	private readonly string _database = Path.Combine(Path.GetTempPath(), $"kumo-cli-{Guid.NewGuid():N}.db");
	private readonly string _export = Path.Combine(Path.GetTempPath(), $"kumo-cli-{Guid.NewGuid():N}");

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	public void Dispose()
	{
		Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
		foreach (var file in new[] { _database, $"{_database}-wal", $"{_database}-shm" })
			File.Delete(file);

		if (Directory.Exists(_export))
			Directory.Delete(_export, recursive: true);
	}

	[Fact]
	public async Task Runs_are_listed_and_a_run_is_found_by_the_start_of_its_id()
	{
		var run = await CrawlAsync();

		var runs = await KumoAsync("runs", _database);
		var stats = await KumoAsync("stats", _database, run.ToString()[..8]);

		Assert.Equal(0, runs.Code);
		Assert.Contains($"{run}  test", runs.Output, StringComparison.Ordinal);
		Assert.Contains("Completed", runs.Output, StringComparison.Ordinal);
		Assert.Equal(0, stats.Code);
		Assert.Contains("Site shop: 2 done, 0 pending, 0 leased, 0 failed, 1 rejected", stats.Output, StringComparison.Ordinal);
		Assert.Contains("ItemPage", stats.Output, StringComparison.Ordinal);
		Assert.Contains("rejected", stats.Output, StringComparison.Ordinal);
		Assert.Contains("titles", stats.Output, StringComparison.Ordinal);
	}

	[Fact]
	public async Task Requests_failures_and_items_are_shown()
	{
		var run = await CrawlAsync();

		var rejected = await KumoAsync("requests", _database, run.ToString(), "--status", "rejected");
		var items = await KumoAsync("items", _database, run.ToString(), "--stage", "titles");
		var failures = await KumoAsync("failures", _database, run.ToString());

		Assert.Contains("https://shop.test/item/2", rejected.Output, StringComparison.Ordinal);
		Assert.DoesNotContain("item/1", rejected.Output, StringComparison.Ordinal);
		Assert.Contains("\"value\":\"one\"", items.Output, StringComparison.Ordinal);
		Assert.Equal(0, failures.Code);
	}

	[Fact]
	public async Task Pages_are_exported_with_their_bodies_and_an_index()
	{
		var run = await CrawlAsync();

		var pages = await KumoAsync("pages", _database, run.ToString(), "--export", _export);

		Assert.Equal(0, pages.Code);
		var index = await File.ReadAllLinesAsync(Path.Combine(_export, "index.jsonl"), Token);
		Assert.Equal(3, index.Length);
		var item = Assert.Single(Directory.GetFiles(_export, "*.txt", SearchOption.AllDirectories), f => File.ReadAllText(f).Contains("one", StringComparison.Ordinal));
		Assert.Equal("<h1>one</h1>", await File.ReadAllTextAsync(item, Token));
		Assert.Contains(index, line => line.Contains("\"status\":404", StringComparison.Ordinal) && line.Contains("#rejected", StringComparison.Ordinal));
	}

	[Fact]
	public async Task A_wrong_command_is_told_how_it_goes()
	{
		await CrawlAsync();

		Assert.Equal(2, (await KumoAsync("explode", _database)).Code);
		Assert.Equal(2, (await KumoAsync("runs")).Code);
		Assert.Equal(1, (await KumoAsync("stats", _database, "ffff")).Code);
		Assert.Equal(1, (await KumoAsync("runs", Path.Combine(_export, "none.db"))).Code);
	}

	private static async Task<(int Code, string Output, string Error)> KumoAsync(params string[] args)
	{
		using var output = new StringWriter();
		using var error = new StringWriter();
		var code = await KumoCli.RunAsync(args, output, error, Token);
		return (code, output.ToString(), error.ToString());
	}

	private async Task<Guid> CrawlAsync()
	{
		var http = new FakeHttp()
			.On("https://shop.test/list", Ok("<h1>list</h1>"))
			.On("https://shop.test/item/1", Ok("<h1>one</h1>"))
			.On("https://shop.test/item/2", Status(HttpStatusCode.NotFound));
		await using var provider = new ServiceCollection()
			.AddSingleton(new KumoOptions { PollInterval = Poll })
			.AddSingleton(new DomainRateLimiterOptions { MinDelay = TimeSpan.Zero })
			.AddKumoSqlite(_database)
			.AddKumo(k => k.AddPipeline("test", p =>
			{
				var shop = p.Site("shop", s =>
				{
					s.PollInterval = Poll;
					s.SetHttpHandler(() => new Shared(http)).Start<TitlePage>("https://shop.test/list").KeepRejected();
				});
				shop.Navigate<ItemLinks>();
				shop.Select("titles", (ItemPage page) => new Title(page.Title));
			}))
			.BuildServiceProvider();
		await provider.MigrateKumoAsync(Token);

		var run = await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);
		Assert.Equal(RunStatus.Completed, run.Status);
		return run.Id;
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
