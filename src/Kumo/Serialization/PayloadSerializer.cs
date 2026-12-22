using System.Text.Json;
using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;

namespace Kumo.Serialization;

/// <summary>Journal payloads as JSON, tagged with the registered type name.</summary>
public sealed class PayloadSerializer(TypeRegistry types, JsonSerializerOptions? options = null)
{
	private readonly JsonSerializerOptions _options = options ?? JsonSerializerOptions.Web;

	public NewJournalEntry ToEntry(object item, EntryRef? parent = null)
	{
		ArgumentNullException.ThrowIfNull(item);

		var type = item.GetType();
		return new NewJournalEntry(types.NameOf(type), JsonSerializer.SerializeToUtf8Bytes(item, type, _options), parent);
	}

	public object FromEntry(JournalEntry entry)
	{
		ArgumentNullException.ThrowIfNull(entry);

		var type = types.Resolve(entry.Type);
		try
		{
			return JsonSerializer.Deserialize(entry.Payload.Span, type, _options)
				?? throw new JsonException("Payload is null.");
		}
		catch (JsonException e)
		{
			throw new InvalidOperationException(
				$"Entry {entry.Seq} cannot be read as '{entry.Type}': {e.Message} " +
				"Journal records may only gain nullable fields.",
				e);
		}
	}
}
