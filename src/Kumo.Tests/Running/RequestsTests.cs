using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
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
	public async Task Pages_go_straight_to_a_sink_and_bodies_into_files()
	{
		var http = Shop();
		var pages = new SeenPages();
		await using var provider = await BuildAsync(p =>
		{
			var shop = p.Site("shop", s => Configure(s, http).Start<TitlePage>("https://shop.test/list"));
			shop.Navigate<ItemLinks>();
			shop.SaveTo(pages);
			shop.SaveTo(new BodyFilesSink<ItemPage>(_directory, page => $"{page.Meta["sku"]}.html"));
		});

		await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);

		Assert.Equal(["https://shop.test/item/1", "https://shop.test/item/2"], pages.Urls.Order(StringComparer.Ordinal));
		Assert.Equal("<h1>one</h1>", await File.ReadAllTextAsync(Path.Combine(_directory, "A1.html"), Token));
		Assert.Equal("<h1>two</h1>", await File.ReadAllTextAsync(Path.Combine(_directory, "B2.html"), Token));
		Assert.Empty(Directory.GetFiles(_directory, "*.part"));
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
