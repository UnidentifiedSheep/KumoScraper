using System.Collections.Concurrent;
using System.Net;
using Kumo.Abstractions.Processing;
using Kumo.Abstractions.Storage;
using Kumo.Fetching;
using Kumo.Running;
using Kumo.Sinks;
using Kumo.Storage.EntityFramework;
using Kumo.Storage.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Kumo.Samples.Shop.Tests;

public sealed class ShopRunTests
{
	private static readonly Dictionary<string, string> Pages = new()
	{
		[Fixture.Base] = "home.html",
		[$"{Fixture.Base}/computers"] = "category-computers.html",
		[$"{Fixture.Base}/computers/laptops"] = "listing-laptops-1.html",
		[$"{Fixture.Base}/product/31"] = "product-31.html",
	};

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	[Fact]
	public async Task Whole_pipeline_runs_from_home_page_to_products()
	{
		var products = new ListSink();
		var services = new ServiceCollection()
			.AddSingleton(new KumoOptions { PollInterval = TimeSpan.FromMilliseconds(50) })
			.AddSingleton(new DomainRateLimiterOptions { MinDelay = TimeSpan.Zero })
			.AddKumoSqliteInMemory()
			.AddKumo(k => k.AddPipeline(new ShopPipeline(products, site => site
				.SetHttpHandler(() => new SavedPages())
				.PollInterval = TimeSpan.FromMilliseconds(50))));

		await using var provider = services.BuildServiceProvider();
		await provider.MigrateKumoAsync(Token);

		var run = await provider.GetRequiredService<IKumoRunner>().RunAsync<ShopPipeline>(Token);

		Assert.Equal(RunStatus.Completed, run.Status);
		var product = Assert.Single(products.Items);
		Assert.Equal("Packard 255 G2", product.Title);
		Assert.Equal(416.99m, product.Price);
		Assert.Equal("Computers / Laptops", product.Category);
		Assert.Equal($"{Fixture.Base}/product/31", product.Url);

		// Everything not saved answered 404 and was rejected, not retried.
		var counts = await provider.GetRequiredService<IKumoStore>().CountAsync(run.Id, ShopPipeline.Site, Token);
		Assert.Equal((0, 0, 0), (counts.Pending, counts.Leased, counts.Failed));
		Assert.Equal(Pages.Count, counts.Done);
	}

	private sealed class ListSink : ItemSink<Product>
	{
		public ConcurrentQueue<Product> Items { get; } = new();

		protected override ValueTask WriteAsync(Product item, ItemOrigin origin, CancellationToken cancellationToken)
		{
			Items.Enqueue(item);
			return ValueTask.CompletedTask;
		}
	}

	private sealed class SavedPages : HttpMessageHandler
	{
		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			if (!Pages.TryGetValue(request.RequestUri!.ToString(), out var file))
				return new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request };

			var html = await File.ReadAllTextAsync(Path.Combine("Fixtures", file), cancellationToken);
			return new HttpResponseMessage(HttpStatusCode.OK)
			{
				Content = new StringContent(html, System.Text.Encoding.UTF8, "text/html"),
				RequestMessage = request,
			};
		}
	}
}
