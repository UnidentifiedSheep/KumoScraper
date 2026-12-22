namespace Kumo.Samples.Shop;

public sealed record Product(
	string Title,
	decimal Price,
	string Description,
	int Reviews,
	int Rating,
	IReadOnlyList<string> Options,
	string? Category,
	string Url);
