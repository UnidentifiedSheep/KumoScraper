using Kumo.Abstractions.Pages;
using Kumo.Tests.Base;

namespace Kumo.Samples.Shop.Tests;

internal static class Fixture
{
	public const string Base = "https://webscraper.io/test-sites/e-commerce/static";

	public static TPage Load<TPage>(string file, string path, Page? parent = null) where TPage : Page, new()
		=> Page.FromFile<TPage>(Path.Combine("Fixtures", file), Base + path, parent: parent);
}
