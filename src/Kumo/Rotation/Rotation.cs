using System.Collections.Concurrent;

namespace Kumo.Rotation;

/// <summary>Round-robin over a list that can be swapped; an item can be rested for a while.</summary>
public abstract class Rotation<T>(TimeProvider time)
	where T : notnull
{
	private readonly ConcurrentDictionary<T, DateTimeOffset> _resting = new();
	private T[] _items = [];
	private int _next = -1;

	public int Count => Volatile.Read(ref _items).Length;

	/// <summary>Puts a new list in and forgets who was resting.</summary>
	protected void Replace(IEnumerable<T> items)
	{
		ArgumentNullException.ThrowIfNull(items);

		var list = items.ToArray();
		if (list.Length == 0)
			throw new ArgumentException("A rotation needs at least one item.", nameof(items));

		Volatile.Write(ref _items, list);
		_resting.Clear();
	}

	/// <summary>The next item that is not resting; when all rest, the one whose rest ends first, so there is always an answer.</summary>
	protected T Next()
	{
		var items = Volatile.Read(ref _items);
		if (items.Length == 0)
			throw new InvalidOperationException("The rotation is empty; it is filled when the run starts.");

		var now = time.GetUtcNow();
		for (var i = 0; i < items.Length; i++)
		{
			var item = items[(int)((uint)Interlocked.Increment(ref _next) % (uint)items.Length)];
			if (!_resting.TryGetValue(item, out var until) || until <= now)
				return item;
		}

		return items.MinBy(item => _resting.GetValueOrDefault(item))!;
	}

	protected void Rest(T item, TimeSpan duration) => _resting[item] = time.GetUtcNow() + duration;
}
