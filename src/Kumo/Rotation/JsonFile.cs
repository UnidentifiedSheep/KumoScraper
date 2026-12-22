using System.Text.Json;

namespace Kumo.Rotation;

internal static class JsonFile
{
	/// <summary>A non-empty JSON array; a missing file or bad JSON says which file and why.</summary>
	public static async Task<List<T>> ReadAsync<T>(string file, string what, CancellationToken cancellationToken)
	{
		var stream = File.OpenRead(file);
		await using (stream.ConfigureAwait(false))
		{
			List<T>? items;
			try
			{
				items = await JsonSerializer.DeserializeAsync<List<T>>(stream, JsonSerializerOptions.Web, cancellationToken).ConfigureAwait(false);
			}
			catch (JsonException e)
			{
				throw new InvalidDataException($"'{file}' is not a JSON array of {what}: {e.Message}", e);
			}

			return items is { Count: > 0 } ? items : throw new InvalidDataException($"'{file}' has no {what}.");
		}
	}
}
