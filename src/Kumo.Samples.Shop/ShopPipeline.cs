using Kumo.Abstractions.Processing;
using Kumo.Fetching;
using Kumo.Pipelines;
using Kumo.Samples.Shop.Navigation;
using Kumo.Samples.Shop.Pages;

namespace Kumo.Samples.Shop;

public static class ShopPipeline
{
	public const string Name = "shop";
	public const string Home = "https://webscraper.io/test-sites/e-commerce/static";

	public static void Configure(PipelineBuilder pipeline, ISink<Product> products, Action<SiteOptions>? site = null)
	{
		ArgumentNullException.ThrowIfNull(pipeline);

		var shop = pipeline.Site(Name, options =>
		{
			options.Start<HomePage>(Home);
			site?.Invoke(options);
		});

		shop.Navigate<HomeLinks>()
			.Navigate<CategoryLinks>()
			.Navigate<ListingLinks>()
			.Process<ProductProcessor, Product>()
			.SaveTo(products, o => o.Streaming());
	}
}
