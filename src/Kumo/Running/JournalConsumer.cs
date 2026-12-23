using Kumo.Abstractions.Failures;
using Kumo.Abstractions.Processing;
using Kumo.Abstractions.Storage;
using Kumo.Failures;
using Kumo.Pipelines;

namespace Kumo.Running;

/// <summary>Reads its source journal from its offset; each entry's output and offset are committed together.</summary>
internal abstract class JournalConsumer : IAsyncDisposable
{
	private const int DefaultReadSize = 50;

	private object? _owned;
	private IAsyncDisposable? _scope;

	protected JournalConsumer(StepDefinition step, ConsumerContext context)
	{
		Step = step;
		Context = context;
		Source = step.Source.Stage(context.Types);
	}

	public string Name => Step.Name;

	protected StepDefinition Step { get; }

	protected ConsumerContext Context { get; }

	protected string Source { get; }

	public StepDefinition Definition => Step;

	/// <summary>Entries read at a time.</summary>
	protected virtual int ReadSize => DefaultReadSize;

	/// <summary>Until cancelled; a waiting step starts reading only when <paramref name="sourceComplete"/> finishes.</summary>
	public async Task RunAsync(Guid runId, Task sourceComplete, CancellationToken cancellationToken)
	{
		if (!Step.Streaming)
			await sourceComplete.WaitAsync(cancellationToken).ConfigureAwait(false);

		var failedReads = 0;
		while (true)
		{
			try
			{
				var offset = await Context.Store.GetOffsetAsync(runId, Name, Context.Partition.Index, cancellationToken).ConfigureAwait(false);
				var entries = await Context.Store.ReadAsync(runId, Source, offset, ReadSize, Context.Partition, cancellationToken)
					.ConfigureAwait(false);
				failedReads = 0;

				if (entries.Count == 0)
				{
					await Task.Delay(Context.PollInterval, Context.Time, cancellationToken).ConfigureAwait(false);
					continue;
				}

				if (!await ConsumeBatchAsync(runId, entries, cancellationToken).ConfigureAwait(false))
					return;
			}
			catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
			{
				var decision = await Context.Failures.DecideAsync(FailureKind.Read, Step.Role, Name, runId, e, ++failedReads)
					.ConfigureAwait(false);
				if (decision.Action == FailureAction.Stop)
					return;

				// A read cannot be skipped, so a skip is a retry at the poll interval.
				var delay = decision.Action == FailureAction.Retry ? decision.Delay : Context.PollInterval;
				await Task.Delay(delay, Context.Time, cancellationToken).ConfigureAwait(false);
			}
		}
	}

	public Partition Partition => Context.Partition;

	public string SourceStage => Source;

	/// <summary>A worker created for this run and the scope it came from are disposed with the consumer.</summary>
	public void Own(object? worker, IAsyncDisposable scope)
	{
		_owned = worker;
		_scope = scope;
	}

	public async ValueTask DisposeAsync()
	{
		await _owned.DisposeIfDisposableAsync().ConfigureAwait(false);
		if (_scope is not null)
			await _scope.DisposeAsync().ConfigureAwait(false);
	}

	/// <summary>The requests and the offset in one transaction.</summary>
	protected async Task EnqueueAsync(
		Guid runId,
		string site,
		JournalEntry entry,
		IReadOnlyList<NewRequest> requests,
		CancellationToken cancellationToken)
	{
		requests = await Context.Limits.TrimAsync(runId, site, requests, cancellationToken).ConfigureAwait(false);
		var transaction = await Context.Store.BeginAsync(runId, cancellationToken).ConfigureAwait(false);
		await using (transaction.ConfigureAwait(false))
		{
			await transaction.EnqueueAsync(site, requests, cancellationToken).ConfigureAwait(false);
			await CommitOffsetAsync(transaction, entry, cancellationToken).ConfigureAwait(false);
			await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
		}
	}

	/// <param name="attempt">1 the first time; more when the same entry is consumed again after a failure.</param>
	protected abstract Task ConsumeAsync(Guid runId, JournalEntry entry, int attempt, CancellationToken cancellationToken);

	/// <summary>Runs the worker, with a context when it takes one.</summary>
	protected IAsyncEnumerable<TOutput> Process<TInput, TOutput>(
		IProcessor<TInput, TOutput> worker,
		TInput input,
		Guid runId,
		JournalEntry entry,
		int attempt,
		CancellationToken cancellationToken)
		=> worker is ContextProcessor<TInput, TOutput> withContext
			? withContext.ProcessAsync(input, new ProcessContext(new ItemOrigin(runId, Source, entry.Seq), Context.Pipeline, Name, attempt), cancellationToken)
			: worker.ProcessAsync(input, cancellationToken);

	/// <summary>Entry by entry, each with its own failure decisions; false when the run stops.</summary>
	protected virtual async Task<bool> ConsumeBatchAsync(Guid runId, IReadOnlyList<JournalEntry> entries, CancellationToken cancellationToken)
	{
		foreach (var entry in entries)
		{
			if (!await ConsumeSafelyAsync(runId, entry, cancellationToken).ConfigureAwait(false))
				return false;
		}

		return true;
	}

	protected Task CommitOffsetAsync(IKumoTransaction transaction, JournalEntry entry, CancellationToken cancellationToken)
		=> transaction.CommitOffsetAsync(Name, Context.Partition.Index, entry.Seq, cancellationToken);

	protected async Task<TInput> LoadAsync<TInput>(Guid runId, JournalEntry entry, CancellationToken cancellationToken)
		=> Step.Source.IsPages
			? (TInput)(object)await Context.Pages.LoadAsync(runId, entry, Step.ParentDepth, cancellationToken).ConfigureAwait(false)
			: (TInput)Context.Payloads.FromEntry(entry);

	protected EntryRef From(JournalEntry entry) => new(Source, entry.Seq);

	/// <summary>False when the run stops.</summary>
	private async Task<bool> ConsumeSafelyAsync(Guid runId, JournalEntry entry, CancellationToken cancellationToken)
	{
		for (var attempt = 1; ; attempt++)
		{
			try
			{
				await ConsumeAsync(runId, entry, attempt, cancellationToken).ConfigureAwait(false);
				return true;
			}
			catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
			{
				var decision = await Context.Failures.DecideAsync(FailureKind.Entry, Step.Role, Name, runId, e, attempt, entry)
					.ConfigureAwait(false);
				switch (decision.Action)
				{
					case FailureAction.Retry:
						await Task.Delay(decision.Delay, Context.Time, cancellationToken).ConfigureAwait(false);
						break;
					case FailureAction.Skip:
						await SkipAsync(runId, entry, e, cancellationToken).ConfigureAwait(false);
						return true;
					default:
						return false;
				}
			}
		}
	}

	private async Task SkipAsync(Guid runId, JournalEntry entry, Exception exception, CancellationToken cancellationToken)
	{
		var transaction = await Context.Store.BeginAsync(runId, cancellationToken).ConfigureAwait(false);
		await using (transaction.ConfigureAwait(false))
		{
			var failure = new NewFailure(FailureKind.Entry, FailureAction.Skip, Name, FailurePolicy.Describe(exception), entry.Seq);
			await transaction.RecordFailureAsync(failure, cancellationToken).ConfigureAwait(false);
			await CommitOffsetAsync(transaction, entry, cancellationToken).ConfigureAwait(false);
			await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
		}
	}
}
