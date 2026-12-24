namespace Kumo.Storage.EntityFramework.Entities;

internal sealed class RawBodyEntity
{
	public RawBodyEntity(Guid runId, ReadOnlySpan<byte> body)
	{
		Key = $"{runId:N}/{Guid.NewGuid():N}";
		RunId = runId;
		(Body, Encoding) = BodyEncoding.Encode(body);
	}

	private RawBodyEntity()
	{
		Key = null!;
		Body = null!;
	}

	public string Key { get; private set; }

	public Guid RunId { get; private set; }

	/// <summary>As <see cref="Encoding"/> says.</summary>
	public byte[] Body { get; private set; }

	/// <summary><see cref="BodyEncoding.Brotli"/> (also every body stored before there was a choice) or <see cref="BodyEncoding.Plain"/>.</summary>
	public int Encoding { get; private set; }

	public byte[] Decompress() => BodyEncoding.Decode(Body, Encoding);
}
