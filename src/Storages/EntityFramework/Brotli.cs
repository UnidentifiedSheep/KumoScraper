using System.IO.Compression;

namespace Kumo.Storage.EntityFramework;

internal static class Brotli
{
	public static byte[] Compress(ReadOnlySpan<byte> data)
	{
		using var output = new MemoryStream();
		using (var brotli = new BrotliStream(output, CompressionLevel.Optimal, leaveOpen: true))
			brotli.Write(data);

		return output.ToArray();
	}

	public static byte[] Decompress(byte[] data)
	{
		using var input = new MemoryStream(data);
		using var brotli = new BrotliStream(input, CompressionMode.Decompress);
		using var output = new MemoryStream();
		brotli.CopyTo(output);
		return output.ToArray();
	}
}
