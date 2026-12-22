using System.Text;
using System.Text.Json;

namespace Kumo.Sinks;

/// <summary>One JSON object per line.</summary>
public sealed class JsonLinesSink<T>(string path, JsonSerializerOptions? options = null) : FileSink<T>(path)
{
	private readonly JsonSerializerOptions _options = options ?? JsonSerializerOptions.Web;

	protected override string Format(IEnumerable<T> items, bool startsFile)
	{
		var text = new StringBuilder();
		foreach (var item in items)
			text.Append(JsonSerializer.Serialize(item, _options)).Append('\n');

		return text.ToString();
	}
}
