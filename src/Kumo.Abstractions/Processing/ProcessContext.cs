namespace Kumo.Abstractions.Processing;

/// <param name="Origin">The input entry: for a step over pages it stays the same even when the step is reprocessed.</param>
/// <param name="Attempt">1 the first time; more when the same input is processed again after a failure.</param>
public sealed record ProcessContext(ItemOrigin Origin, string Pipeline, string Step, int Attempt)
{
	/// <summary>One per input and step: the same on a retry and after a crash, for idempotent calls.</summary>
	public string Key => $"{Origin.Key}:{Step}";
}
