namespace Kumo.Fetching;

/// <summary>At most so many holders at once, the rest wait in turn; the limit only tightens, but may adapt beneath it.</summary>
internal sealed class ConcurrencyGate
{
	private readonly Lock _lock = new();
	private readonly LinkedList<TaskCompletionSource> _waiting = [];
	private int _limit = int.MaxValue;
	private int _adapted = int.MaxValue;
	private int _active;

	/// <summary>What it lets in now.</summary>
	public int Allowed
	{
		get
		{
			lock (_lock)
				return AllowedNow;
		}
	}

	private int AllowedNow => Math.Min(_limit, _adapted);

	/// <summary>When several users share the gate, the smallest limit wins.</summary>
	public void Tighten(int limit)
	{
		lock (_lock)
			_limit = Math.Min(_limit, limit);
	}

	/// <summary>Beneath the limit: half as many after a missed answer, one more with each answer, never below one.</summary>
	public void Adapt(bool answered)
	{
		lock (_lock)
		{
			var now = AllowedNow;
			_adapted = answered ? Math.Min(_limit, now + 1) : Math.Max(1, now / 2);
			Admit();
		}
	}

	public async ValueTask EnterAsync(CancellationToken cancellationToken)
	{
		TaskCompletionSource turn;
		LinkedListNode<TaskCompletionSource> node;
		lock (_lock)
		{
			if (_active < AllowedNow)
			{
				_active++;
				return;
			}

			turn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			node = _waiting.AddLast(turn);
		}

		// A turn handed over before the cancellation stays ours; the caller gives it back.
		await using (cancellationToken.Register(() => Cancel(node, cancellationToken)).ConfigureAwait(false))
			await turn.Task.ConfigureAwait(false);
	}

	public void Exit()
	{
		lock (_lock)
		{
			_active--;
			Admit();
		}
	}

	private void Admit()
	{
		while (_active < AllowedNow && _waiting.First is { } next)
		{
			_waiting.RemoveFirst();
			_active++;
			next.Value.TrySetResult();
		}
	}

	private void Cancel(LinkedListNode<TaskCompletionSource> node, CancellationToken cancellationToken)
	{
		lock (_lock)
		{
			if (node.List is null)
				return;

			_waiting.Remove(node);
		}

		node.Value.TrySetCanceled(cancellationToken);
	}
}
