namespace Kumo.Running;

/// <summary>The run cannot go on with the pipeline as it is defined now; nothing of it was started.</summary>
public sealed class IncompatibleRunException : InvalidOperationException
{
	public IncompatibleRunException(Guid runId, IReadOnlyList<string> reasons)
		: base($"Run {runId} cannot go on with the pipeline as it is now: {string.Join("; ", reasons)}.")
	{
		RunId = runId;
		Reasons = reasons;
	}

	public Guid RunId { get; }

	public IReadOnlyList<string> Reasons { get; }
}
