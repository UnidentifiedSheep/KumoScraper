namespace Kumo.Fetching;

/// <summary>At most so many holders at once, the rest wait in turn; the limit only tightens.</summary>
internal sealed class ConcurrencyGate
{
	private readonly Lock _lock = new();
	private readonly LinkedList<TaskCompletionSource> _waiting = [];
	private int _limit = int.MaxValue;
	private int _active;

	/// <summary>When several users share the gate, the smallest limit wins.</summary>
	public void Tighten(int limit)
	{
		lock (_lock)
			_limit = Math.Min(_limit, limit);
	}

	public async ValueTask EnterAsync(CancellationToken cancellationToken)
	{
		TaskCompletionSource turn;
		LinkedListNode<TaskCompletionSource> node;
		lock (_lock)
		{
			if (_active < _limit)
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
			while (_active < _limit && _waiting.First is { } next)
			{
				_waiting.RemoveFirst();
				_active++;
				next.Value.TrySetResult();
			}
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
