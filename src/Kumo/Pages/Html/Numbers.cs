using System.Globalization;
using System.Text;

namespace Kumo.Pages.Html;

/// <summary>
/// The last <c>,</c> or <c>.</c> followed by 1–2 digits is the decimal separator;
/// other separators, spaces and currency signs are dropped.
/// </summary>
internal static class Numbers
{
	public static bool TryParse(string text, out decimal value)
	{
		value = 0;

		var lastSeparator = text.LastIndexOfAny([',', '.']);
		var decimalAt = lastSeparator >= 0 && DigitsAfter(text, lastSeparator) is 1 or 2 ? lastSeparator : -1;

		var number = new StringBuilder(text.Length);
		for (var i = 0; i < text.Length; i++)
		{
			var c = text[i];
			if (char.IsAsciiDigit(c))
				number.Append(c);
			else if (i == decimalAt)
				number.Append('.');
			else if (c == '-' && number.Length == 0)
				number.Append(c);
		}

		return number.Length > 0
			&& char.IsAsciiDigit(number[^1])
			&& decimal.TryParse(number.ToString(), NumberStyles.Number, CultureInfo.InvariantCulture, out value);
	}

	private static int DigitsAfter(string text, int index)
	{
		var digits = 0;
		for (var i = index + 1; i < text.Length; i++)
		{
			if (char.IsAsciiDigit(text[i]))
				digits++;
			else if (text[i] is ',' or '.')
				return 0;
		}

		return digits;
	}
}
