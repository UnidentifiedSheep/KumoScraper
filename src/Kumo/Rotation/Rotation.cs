using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

namespace Kumo.Rotation;

/// <summary>Round-robin over a list that can be swapped; an item can be rested for a while.</summary>
public abstract class Rotation<T>(TimeProvider time)
	where T : notnull
{
	private readonly ConcurrentDictionary<T, DateTimeOffset> _resting = new();
	private T[] _items = [];
	private int _next = -1;

	public int Count => Volatile.Read(ref _items).Length;

	protected TimeProvider Time => time;

	protected IReadOnlyList<T> Items => Volatile.Read(ref _items);

	protected bool IsResting(T item) => _resting.TryGetValue(item, out var until) && until > time.GetUtcNow();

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
	protected T Next() => TryNext(static _ => true, out var item) ? item : throw new InvalidOperationException("The rotation is empty.");

	/// <summary>Like <see cref="Next"/> among the items <paramref name="usable"/> lets in; false when it lets in none.</summary>
	protected bool TryNext(Func<T, bool> usable, [MaybeNullWhen(false)] out T item)
	{
		ArgumentNullException.ThrowIfNull(usable);

		var items = Volatile.Read(ref _items);
		if (items.Length == 0)
			throw new InvalidOperationException("The rotation is empty; it is filled when the run starts.");

		var now = time.GetUtcNow();
		for (var i = 0; i < items.Length; i++)
		{
			item = items[(int)((uint)Interlocked.Increment(ref _next) % (uint)items.Length)];
			if (usable(item) && (!_resting.TryGetValue(item, out var until) || until <= now))
				return true;
		}

		var found = false;
		item = default;
		var soonest = DateTimeOffset.MaxValue;
		foreach (var candidate in items)
		{
			var until = _resting.GetValueOrDefault(candidate);
			if (usable(candidate) && (!found || until < soonest))
				(item, soonest, found) = (candidate, until, true);
		}

		return found;
	}

	protected void Rest(T item, TimeSpan duration) => _resting[item] = time.GetUtcNow() + duration;
}
