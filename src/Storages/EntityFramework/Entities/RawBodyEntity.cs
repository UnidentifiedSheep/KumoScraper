namespace Kumo.Storage.EntityFramework.Entities;

internal sealed class RawBodyEntity
{
	public RawBodyEntity(Guid runId, ReadOnlySpan<byte> body)
	{
		Key = $"{runId:N}/{Guid.NewGuid():N}";
		RunId = runId;
		Body = Brotli.Compress(body);
	}

	private RawBodyEntity()
	{
		Key = null!;
		Body = null!;
	}

	public string Key { get; private set; }

	public Guid RunId { get; private set; }

	/// <summary>Brotli-compressed.</summary>
	public byte[] Body { get; private set; }

	public byte[] Decompress() => Brotli.Decompress(Body);
}
