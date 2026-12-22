using Kumo.Pages.Html;

namespace Kumo.Tests.Pages;

public sealed class NumbersTests
{
	[Theory]
	[InlineData("1 234,56 ₽", "1234.56")]
	[InlineData("1 234,56 ₽", "1234.56")]
	[InlineData("$1,234.56", "1234.56")]
	[InlineData("1.234,56 €", "1234.56")]
	[InlineData("1.234", "1234")]
	[InlineData("1,234,567", "1234567")]
	[InlineData("12,5", "12.5")]
	[InlineData("99", "99")]
	[InlineData("-15.00", "-15.00")]
	[InlineData("Цена: 2 500 руб.", "2500")]
	public void Parses(string text, string expected)
	{
		Assert.True(Numbers.TryParse(text, out var value));
		Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), value);
	}

	[Theory]
	[InlineData("")]
	[InlineData("call us")]
	[InlineData("-")]
	public void Rejects(string text) => Assert.False(Numbers.TryParse(text, out _));
}
