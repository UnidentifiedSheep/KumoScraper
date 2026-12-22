namespace Kumo.Abstractions.Failures;

public enum FailureAction
{
	/// <summary>Entry: move past it; request: fail it. Recorded in the run's failures.</summary>
	Skip,

	/// <summary>Entry or read: try again after the delay; request: back to the queue, counted as an attempt.</summary>
	Retry,

	/// <summary>The run stops as failed with this exception and can be resumed.</summary>
	Stop,
}
