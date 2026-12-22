using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace Kumo.Sinks;

/// <summary>RFC 4180 with a header from the public properties; invariant numbers, ISO dates, collections as JSON in the cell.</summary>
public sealed class CsvSink<T>(string path) : FileSink<T>(path)
{
	private static readonly PropertyInfo[] Columns =
		[.. typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanRead && p.GetIndexParameters().Length == 0)];

	protected override string Format(IEnumerable<T> items, bool startsFile)
	{
		var text = new StringBuilder();
		if (startsFile)
			Row(text, Columns.Select(c => c.Name));

		foreach (var item in items)
			Row(text, Columns.Select(c => Cell(c.GetValue(item))));

		return text.ToString();
	}

	private static void Row(StringBuilder text, IEnumerable<string> cells)
		=> text.AppendJoin(',', cells.Select(Escape)).Append("\r\n");

	private static string Cell(object? value)
		=> value switch
		{
			null => "",
			string s => s,
			DateTime d => d.ToString("O", CultureInfo.InvariantCulture),
			DateTimeOffset d => d.ToString("O", CultureInfo.InvariantCulture),
			bool b => b ? "true" : "false",
			Enum e => e.ToString(),
			Uri u => u.ToString(),
			IFormattable f when value.GetType().IsPrimitive || value is decimal or Guid or TimeSpan => f.ToString(null, CultureInfo.InvariantCulture),
			_ => JsonSerializer.Serialize(value, value.GetType(), JsonSerializerOptions.Web),
		};

	private static string Escape(string cell)
		=> cell.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? $"\"{cell.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : cell;
}
