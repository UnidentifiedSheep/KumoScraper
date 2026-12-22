namespace Kumo.Pages.Json;

internal static class JsonBody
{
	private static ReadOnlySpan<byte> Utf8Bom => [0xEF, 0xBB, 0xBF];

	public static ReadOnlyMemory<byte> WithoutBom(ReadOnlyMemory<byte> body)
		=> body.Span.StartsWith(Utf8Bom) ? body[Utf8Bom.Length..] : body;
}
