namespace Kumo.Abstractions.Failures;

public sealed record FailureDecision
{
	private FailureDecision(FailureAction action, TimeSpan delay)
	{
		Action = action;
		Delay = delay;
	}

	public static FailureDecision Skip { get; } = new(FailureAction.Skip, TimeSpan.Zero);

	public static FailureDecision Stop { get; } = new(FailureAction.Stop, TimeSpan.Zero);

	public FailureAction Action { get; }

	public TimeSpan Delay { get; }

	public static FailureDecision Retry(TimeSpan delay)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero);
		return new FailureDecision(FailureAction.Retry, delay);
	}
}
