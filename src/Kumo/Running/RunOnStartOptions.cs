using Kumo.Abstractions.Pages;

namespace Kumo.Running;

/// <summary>Set in code, and over it from configuration: <c>Kumo:RunOnStart:{pipeline}</c>, e.g. <c>--Kumo:RunOnStart:shop:Limits:ArticlePage=1000</c>.</summary>
public sealed class RunOnStartOptions
{
	private readonly Dictionary<Type, int> _limits = [];

	internal RunOnStartOptions(string pipeline) => Pipeline = pipeline;

	public string Pipeline { get; }

	/// <summary>Continue the latest run if it is not completed instead of starting a new one.</summary>
	public bool ResumeUnfinished { get; set; } = true;

	/// <summary>See <see cref="ResumeOptions.ReleaseLeases"/>.</summary>
	public bool ReleaseLeases { get; set; }

	/// <summary>Stop the application once the runs of every <c>RunOnStart</c> pipeline have finished, not this one's alone; a failed run sets exit code 1.</summary>
	public bool StopApplicationWhenDone { get; set; }

	/// <summary>For the run started or resumed now; see <see cref="RunOptions.MaxRequests"/>.</summary>
	public int? MaxRequests
	{
		get;
		set
		{
			if (value is { } max)
				ArgumentOutOfRangeException.ThrowIfLessThan(max, 1);

			field = value;
		}
	}

	public IReadOnlyDictionary<Type, int> Limits => _limits;

	/// <summary>Instead of running, reprocess the latest run, which must be completed.</summary>
	public bool Reprocesses { get; private set; }

	public string? ReprocessFrom { get; private set; }

	/// <summary>For the run started or resumed now; see <see cref="RunOptions.Limit{TPage}(int)"/>.</summary>
	public RunOnStartOptions Limit<TPage>(int max) where TPage : Page => Limit(typeof(TPage), max);

	public RunOnStartOptions Limit(Type pageType, int max)
	{
		Page.EnsurePageType(pageType);
		ArgumentOutOfRangeException.ThrowIfLessThan(max, 1);
		_limits[pageType] = max;
		return this;
	}

	/// <param name="from">That step and what follows start over; null: steps catch up.</param>
	public RunOnStartOptions Reprocess(string? from = null)
	{
		Reprocesses = true;
		ReprocessFrom = from;
		return this;
	}

	internal ResumeOptions ToLaunch()
	{
		var launch = new ResumeOptions { ReleaseLeases = ReleaseLeases, MaxRequests = MaxRequests };
		foreach (var (page, max) in _limits)
			launch.Limit(page, max);

		return launch;
	}
}
