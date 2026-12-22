using System.Text;
using Kumo.Abstractions.Http;
using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;
using Kumo.Pages.Html;
using Kumo.Serialization;

namespace Kumo.Tests.Serialization;

public sealed class SerializationTests
{
	private readonly TypeRegistry _types = TypeRegistry.Create([typeof(Plain), typeof(Pinned), typeof(ProductPage)]);

	[Fact]
	public void Name_is_full_name_or_pinned_by_attribute()
	{
		Assert.Equal(typeof(Plain).FullName, _types.NameOf(typeof(Plain)));
		Assert.Equal("shop.product", _types.NameOf(typeof(Pinned)));
		Assert.Equal(typeof(Pinned), _types.Resolve("shop.product"));
	}

	[Fact]
	public void Same_name_for_two_types_fails_at_startup()
		=> Assert.Throws<ArgumentException>(() => TypeRegistry.Create([typeof(Pinned), typeof(PinnedTwin)]));

	[Fact]
	public void Duplicates_of_one_type_are_fine()
		=> Assert.Single(TypeRegistry.Create([typeof(Plain), typeof(Plain)]).Types);

	[Fact]
	public void Unregistered_type_throws()
		=> Assert.Throws<InvalidOperationException>(() => _types.NameOf(typeof(PinnedTwin)));

	[Fact]
	public void Unknown_name_throws_with_hint()
	{
		var e = Assert.Throws<InvalidOperationException>(() => _types.Resolve("old.Name"));

		Assert.Contains("[KumoType(\"old.Name\")]", e.Message, StringComparison.Ordinal);
	}

	[Fact]
	public void Request_round_trips()
	{
		var serializer = new RequestSerializer(_types);
		var request = Request.Post<ProductPage>("https://shop.test/api", Encoding.UTF8.GetBytes("q=1"), "text/plain")
			with { Priority = 5 };

		var copy = serializer.Deserialize(serializer.Serialize(request));

		Assert.Equal(request.Url, copy.Url);
		Assert.Equal(typeof(ProductPage), copy.PageType);
		Assert.Equal("POST", copy.Method);
		Assert.Equal("text/plain", copy.Headers?["Content-Type"]);
		Assert.Equal("q=1", Encoding.UTF8.GetString(copy.Body.Span));
		Assert.Equal(5, copy.Priority);
	}

	[Fact]
	public void Payload_round_trips_with_parent()
	{
		var serializer = new PayloadSerializer(_types);
		var parent = new EntryRef("shop:ProductPage", 3);

		var entry = serializer.ToEntry(new Pinned("OC90", 12.5m), parent);
		var item = serializer.FromEntry(new JournalEntry(1, entry.Type, entry.Payload, entry.Parent));

		Assert.Equal("shop.product", entry.Type);
		Assert.Equal(parent, entry.Parent);
		Assert.Equal(new Pinned("OC90", 12.5m), item);
	}

	[Fact]
	public void Unreadable_payload_explains_the_rule()
	{
		var serializer = new PayloadSerializer(_types);

		var e = Assert.Throws<InvalidOperationException>(
			() => serializer.FromEntry(new JournalEntry(1, "shop.product", "{\"price\":\"oops\"}"u8.ToArray(), null)));

		Assert.Contains("nullable", e.Message, StringComparison.Ordinal);
	}

	private sealed record Plain(string Value);

	[KumoType("shop.product")]
	private sealed record Pinned(string Sku, decimal Price);

	[KumoType("shop.product")]
	private sealed record PinnedTwin(string Sku);

	private sealed class ProductPage : HtmlPage;
}
