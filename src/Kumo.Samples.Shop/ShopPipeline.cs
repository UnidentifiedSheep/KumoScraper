using Kumo.Abstractions.Processing;
using Kumo.Fetching;
using Kumo.Pipelines;
using Kumo.Samples.Shop.Navigation;
using Kumo.Samples.Shop.Pages;

namespace Kumo.Samples.Shop;

/// <param name="site">Lets tests answer from saved pages instead of the network.</param>
public sealed class ShopPipeline(ISink<Product> products, Action<SiteOptions>? site = null) : IPipelineDefinition
{
	public const string Site = "shop";
	public const string Home = "https://webscraper.io/test-sites/e-commerce/static";

	public string StableName => "shop";

	public void Define(PipelineBuilder pipeline)
	{
		ArgumentNullException.ThrowIfNull(pipeline);

		var shop = pipeline.Site(Site, options =>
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
