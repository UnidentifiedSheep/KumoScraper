using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Kumo.Abstractions.Failures;
using Kumo.Abstractions.Http;
using Kumo.Abstractions.Pages;
using Kumo.Abstractions.Processing;
using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;
using Kumo.Fetching;
using Kumo.Pipelines;
using Kumo.Running;
using Kumo.Sinks;
using Kumo.Tests.Fetching;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using static Kumo.Tests.Fetching.FakeHttp;
using Title = Kumo.Tests.Running.KumoRunnerTests.Title;
using TitlePage = Kumo.Tests.Running.KumoRunnerTests.TitlePage;

namespace Kumo.Tests.Running;

public sealed class RequestsTests : IDisposable
{
	private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(20);

	private readonly string _directory = Path.Combine(Path.GetTempPath(), $"kumo-bodies-{Guid.NewGuid():N}");

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	public void Dispose()
	{
		if (Directory.Exists(_directory))
			Directory.Delete(_directory, recursive: true);
	}

	[Fact]
	public async Task Data_put_on_a_request_reaches_the_page_it_brings()
	{
		var http = Shop();
		var sink = new Titles();
		await using var provider = await BuildAsync(p =>
		{
			var shop = p.Site("shop", s => Configure(s, http).Start<TitlePage>("https://shop.test/list"));
			shop.Navigate<ItemLinks>();
			shop.Select("items", (ItemPage page) => new Title($"{page.Meta["sku"]}:{page.Title}")).SaveTo(sink);
		});

		await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);

		Assert.Equal(["A1:one", "B2:two"], sink.Items.Order(StringComparer.Ordinal));
	}

	[Fact]
	public void Data_on_a_request_is_kept_but_does_not_make_it_another_request()
	{
		var plain = Request.Get<ItemPage>("https://shop.test/item/1");
		var tagged = plain.With("sku", "A1").With("lang", "en");
		var types = TypeRegistry.Create([typeof(ItemPage)]);
		var serializer = new RequestSerializer(types);

		var back = serializer.Deserialize(serializer.Serialize(tagged));

		Assert.Equal(new Dictionary<string, string> { ["sku"] = "A1", ["lang"] = "en" }, back.Meta);
		Assert.Null(plain.Meta);
		Assert.Equal(RequestFingerprint.Compute(plain), RequestFingerprint.Compute(tagged));
	}

	[Fact]
	public async Task A_site_takes_no_more_requests_than_its_limit()
	{
		var http = Shop();
		await using var provider = await BuildAsync(p =>
		{
			var shop = p.Site("shop", s =>
			{
				Configure(s, http).Start<TitlePage>("https://shop.test/list");
				s.MaxRequests = 2;
			});
			shop.Navigate<ItemLinks>();
		});

		var run = await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);

		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.Equal(2, (await provider.GetRequiredService<IKumoStore>().CountAsync(run.Id, "shop", Token)).Total);
		Assert.Equal(2, http.Requests.Count);
	}

	[Fact]
	public async Task A_limit_per_page_type_takes_a_slice_from_top_to_bottom()
	{
		var http = new FakeHttp()
			.On("https://shop.test/list/1", Ok(Links(lists: [2, 3], items: ["1a", "1b"])))
			.On("https://shop.test/list/2", Ok(Links(lists: [3, 4], items: ["2a", "2b"])))
			.On("https://shop.test/list/3", Ok(Links(lists: [4], items: ["3a"])));
		await using var provider = await BuildAsync(p => p
			.Site("shop", s => Configure(s, http).Start<ListPage>("https://shop.test/list/1").MaxRequestsOf<ListPage>(2))
			.Navigate<ListLinks>());

		var run = await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);

		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.Equal(["/item/1a", "/item/1b", "/item/2a", "/item/2b", "/list/1", "/list/2"], Paths(http));
	}

	[Fact]
	public async Task Stats_count_requests_by_page_type()
	{
		var http = new FakeHttp()
			.On("https://shop.test/list/1", Ok(Links(lists: [2], items: ["1", "2"])))
			.On("https://shop.test/list/2", Ok(Links(lists: [], items: ["3"])));
		await using var provider = await BuildAsync(p => p
			.Site("shop", s => Configure(s, http).Start<ListPage>("https://shop.test/list/1"))
			.Navigate<ListLinks>());
		var runner = provider.GetRequiredService<IKumoRunner>();

		var run = await runner.RunAsync("test", Token);
		var byType = (await runner.GetStatsAsync(run.Id, Token)).ByPageType["shop"];

		Assert.Equal((2, 3), (byType[nameof(ListPage)].Done, byType[nameof(ItemPage)].Total));
	}

	[Fact]
	public async Task A_request_already_in_a_limit_takes_no_second_place()
	{
		var http = new FakeHttp()
			.On("https://shop.test/list/1", Ok(Links(lists: [2], items: ["1", "2"])))
			.On("https://shop.test/list/2", Ok(Links(lists: [], items: ["2", "3", "4"])));
		await using var provider = await BuildAsync(p => p
			.Site("shop", s => Configure(s, http).Start<ListPage>("https://shop.test/list/1").MaxRequestsOf<ItemPage>(3))
			.Navigate<ListLinks>());

		await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);

		Assert.Equal(["/item/1", "/item/2", "/item/3", "/list/1", "/list/2"], Paths(http));
	}

	[Fact]
	public async Task A_resumed_run_counts_what_its_queue_already_holds()
	{
		await using var provider = await BuildAsync(p => p.Site("shop", s => s.Start<ListPage>("https://shop.test/list/1")).Navigate<ListLinks>());
		var store = provider.GetRequiredService<IKumoStore>();
		var run = await store.CreateRunAsync("test", Token);
		var transaction = await store.BeginAsync(run.Id, Token);
		await using (transaction)
		{
			await transaction.EnqueueAsync("shop", [new NewRequest(List(1)), new NewRequest(List(2))], Token);
			await transaction.CommitAsync(Token);
		}

		var limits = new RequestLimits(store, [new SiteOptions("shop").MaxRequestsOf<ListPage>(2)], NullLogger.Instance);
		var kept = await limits.TrimAsync(run.Id, "shop", [new NewRequest(List(3)), new NewRequest(List(1))], Token);

		Assert.Equal([List(1).Url], kept.Select(r => r.Request.Url));
	}

	[Fact]
	public async Task Pages_go_straight_to_a_sink_and_bodies_into_files()
	{
		var http = Shop();
		var pages = new SeenPages();
		await using var provider = await BuildAsync(p =>
		{
			var shop = p.Site("shop", s => Configure(s, http).Start<TitlePage>("https://shop.test/list"));
			shop.Navigate<ItemLinks>();
			shop.SaveTo(pages);
			shop.SaveTo(new BodyFilesSink<ItemPage>(_directory, page => $"{page.Meta["sku"]}.html"), o => o.Parallelism(3));
		});
		var runner = provider.GetRequiredService<IKumoRunner>();

		var run = await runner.RunAsync("test", Token);
		var stats = await runner.GetStatsAsync(run.Id, Token);

		Assert.Equal(["https://shop.test/item/1", "https://shop.test/item/2"], pages.Urls.Order(StringComparer.Ordinal));
		Assert.Equal("<h1>one</h1>", await File.ReadAllTextAsync(Path.Combine(_directory, "A1.html"), Token));
		Assert.Equal("<h1>two</h1>", await File.ReadAllTextAsync(Path.Combine(_directory, "B2.html"), Token));
		Assert.Empty(Directory.GetFiles(_directory, "*.part"));
		Assert.Equal(
			["BodyFilesSink<ItemPage> 2 written", "SeenPages 2 written"],
			stats.Steps.Where(s => s.Role == StageRole.Sink).Select(s => s.Line).Order(StringComparer.Ordinal));
	}

	[Fact]
	public async Task A_file_name_may_not_lead_out_of_its_directory()
	{
		var sink = new BodyFilesSink<ItemPage>(_directory, _ => "../escaped.html");
		using var page = Page.Create<ItemPage>(new Response
		{
			Request = Request.Get<ItemPage>("https://shop.test/item/1"),
			Url = new Uri("https://shop.test/item/1"),
			StatusCode = 200,
			Headers = new Dictionary<string, string>(),
			Body = "<h1>x</h1>"u8.ToArray(),
			FetchedAt = DateTimeOffset.UnixEpoch,
		});

		await Assert.ThrowsAsync<InvalidOperationException>(
			() => sink.WriteAsync([new SinkItem<ItemPage>(page, new ItemOrigin(Guid.NewGuid(), "pages", 1))], Token).AsTask());
	}

	private static Request List(int page) => Request.Get<ListPage>($"https://shop.test/list/{page}");

	private static string Links(int[] lists, string[] items)
		=> string.Concat(lists.Select(l => $"<a class=list href=/list/{l}></a>").Concat(items.Select(i => $"<a class=item href=/item/{i}></a>")));

	private static IReadOnlyList<string> Paths(FakeHttp http)
		=> [.. http.Requests.Select(r => r.RequestUri!.AbsolutePath).Order(StringComparer.Ordinal)];

	private static FakeHttp Shop()
		=> new FakeHttp()
			.On("https://shop.test/list", Ok("<h1>list</h1>"))
			.On("https://shop.test/item/1", Ok("<h1>one</h1>"))
			.On("https://shop.test/item/2", Ok("<h1>two</h1>"));

	private static SiteOptions Configure(SiteOptions site, FakeHttp http)
	{
		site.PollInterval = Poll;
		return site.SetHttpHandler(() => new Shared(http));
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

	public sealed class ItemPage : Kumo.Pages.Html.HtmlPage
	{
		public string Title => Document.QuerySelector("h1")!.TextContent;
	}

	public sealed class ListPage : Kumo.Pages.Html.HtmlPage
	{
	}

	public sealed class ListLinks : IProcessor<ListPage, Request>
	{
		public async IAsyncEnumerable<Request> ProcessAsync(ListPage input, [EnumeratorCancellation] CancellationToken cancellationToken)
		{
			foreach (var link in input.Document.QuerySelectorAll("a.list"))
				yield return Request.Get<ListPage>(link.GetAttribute("href")!);

			foreach (var link in input.Document.QuerySelectorAll("a.item"))
				yield return Request.Get<ItemPage>(link.GetAttribute("href")!);

			await Task.CompletedTask;
		}
	}

	public sealed class ItemLinks : IProcessor<TitlePage, Request>
	{
		public async IAsyncEnumerable<Request> ProcessAsync(TitlePage input, [EnumeratorCancellation] CancellationToken cancellationToken)
		{
			yield return Request.Get<ItemPage>("/item/1").With("sku", "A1");
			yield return Request.Get<ItemPage>("/item/2").With("sku", "B2");
			await Task.CompletedTask;
		}
	}

	private sealed class Titles : ItemSink<Title>
	{
		private readonly ConcurrentQueue<string> _items = new();

		public IReadOnlyList<string> Items => [.. _items];

		protected override ValueTask WriteAsync(Title item, ItemOrigin origin, CancellationToken cancellationToken)
		{
			_items.Enqueue(item.Value);
			return ValueTask.CompletedTask;
		}
	}

	private sealed class SeenPages : ItemSink<ItemPage>
	{
		private readonly ConcurrentQueue<string> _urls = new();

		public IReadOnlyList<string> Urls => [.. _urls];

		protected override ValueTask WriteAsync(ItemPage item, ItemOrigin origin, CancellationToken cancellationToken)
		{
			Assert.False(item.Body.IsEmpty);
			_urls.Enqueue(item.Url.ToString());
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
