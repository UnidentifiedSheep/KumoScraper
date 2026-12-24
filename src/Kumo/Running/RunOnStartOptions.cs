namespace Kumo.Running;

public sealed class RunOnStartOptions
{
	internal RunOnStartOptions(string pipeline) => Pipeline = pipeline;

	public string Pipeline { get; }

	/// <summary>Continue the latest run if it is not completed instead of starting a new one.</summary>
	public bool ResumeUnfinished { get; set; } = true;

	/// <summary>See <see cref="ResumeOptions.ReleaseLeases"/>.</summary>
	public bool ReleaseLeases { get; set; }

	/// <summary>Stop the application once the runs of every <c>RunOnStart</c> pipeline have finished, not this one's alone; a failed run sets exit code 1.</summary>
	public bool StopApplicationWhenDone { get; set; }
}
