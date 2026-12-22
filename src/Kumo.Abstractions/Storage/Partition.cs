namespace Kumo.Abstractions.Storage;

/// <summary>Entries whose <c>seq % Count == Index</c>; lets n workers share a journal.</summary>
public readonly record struct Partition
{
	public Partition(int index, int count)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
		ArgumentOutOfRangeException.ThrowIfNegative(index);
		ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, count);

		Index = index;
		Count = count;
	}

	public static Partition All => new(0, 1);

	public int Index { get; }

	public int Count { get; }

	public bool Contains(long seq) => seq % Count == Index;
}
