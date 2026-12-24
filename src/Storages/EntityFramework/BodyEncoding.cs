namespace Kumo.Storage.EntityFramework;

/// <summary>How a raw body is stored: compressed with brotli unless it is a format that is compressed already.</summary>
internal static class BodyEncoding
{
	public const int Brotli = 0;

	public const int Plain = 1;

	// Kept plain unless brotli takes at least this much off.
	private const double Worth = 0.95;

	public static (byte[] Stored, int Encoding) Encode(ReadOnlySpan<byte> body)
	{
		if (!LooksCompressed(body))
		{
			var packed = EntityFramework.Brotli.Compress(body);
			if (packed.Length < body.Length * Worth)
				return (packed, Brotli);
		}

		return (body.ToArray(), Plain);
	}

	public static byte[] Decode(byte[] stored, int encoding) => encoding == Plain ? stored : EntityFramework.Brotli.Decompress(stored);

	/// <summary>Images, archives, fonts and video by their first bytes: compressing them again costs time and saves nothing.</summary>
	public static bool LooksCompressed(ReadOnlySpan<byte> body)
		=> body.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])
			|| body.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G'])
			|| body.StartsWith("GIF8"u8)
			|| (body.StartsWith("RIFF"u8) && body.Length >= 12 && body[8..12].SequenceEqual("WEBP"u8))
			|| (body.Length >= 8 && body[4..8].SequenceEqual("ftyp"u8))
			|| body.StartsWith((ReadOnlySpan<byte>)[(byte)'P', (byte)'K', 0x03, 0x04])
			|| body.StartsWith((ReadOnlySpan<byte>)[0x1F, 0x8B])
			|| body.StartsWith((ReadOnlySpan<byte>)[0x28, 0xB5, 0x2F, 0xFD])
			|| body.StartsWith((ReadOnlySpan<byte>)[0xFD, (byte)'7', (byte)'z', (byte)'X', (byte)'Z', 0x00])
			|| body.StartsWith((ReadOnlySpan<byte>)[(byte)'7', (byte)'z', 0xBC, 0xAF, 0x27, 0x1C])
			|| body.StartsWith("Rar!"u8)
			|| body.StartsWith("BZh"u8)
			|| body.StartsWith("wOF2"u8)
			|| body.StartsWith("wOFF"u8);
}
