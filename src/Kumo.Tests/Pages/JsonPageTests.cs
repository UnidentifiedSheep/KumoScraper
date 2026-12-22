using System.Text;
using System.Text.Json;
using Kumo.Abstractions.Pages;
using Kumo.Pages.Json;
using Kumo.Tests.Base;

namespace Kumo.Tests.Pages;

public sealed class JsonPageTests
{
	[Fact]
	public void Deserializes_dto_with_web_defaults()
	{
		using var page = Load<ProductApiPage>("""{ "sku": "OC90", "price": "12.5" }""");

		Assert.Equal(new ProductDto("OC90", 12.5m), page.Document);
	}

	[Fact]
	public void Skips_utf8_bom()
	{
		var body = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("""{ "sku": "A" }""")).ToArray();
		using var page = Page.FromBytes<ProductApiPage>(body, "https://api.test/p");

		Assert.Equal("A", page.Document.Sku);
	}

	[Fact]
	public void Null_body_throws()
	{
		using var page = Load<ProductApiPage>("null");

		Assert.Throws<JsonException>(() => page.Document);
	}

	[Fact]
	public void Raw_json_document()
	{
		using var page = Load<RawApiPage>("""{ "items": [1, 2, 3] }""");

		Assert.Equal(3, page.Document.RootElement.GetProperty("items").GetArrayLength());
	}

	private static TPage Load<TPage>(string json) where TPage : Page, new()
		=> Page.FromString<TPage>(json, "https://api.test/p", "application/json");
}

file sealed record ProductDto(string Sku, decimal Price);

file sealed class ProductApiPage : JsonPage<ProductDto>;

file sealed class RawApiPage : JsonPage;
