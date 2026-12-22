using Kumo.Abstractions.Storage;
using Kumo.Pipelines;

namespace Kumo.Tests.Pipelines;

public sealed class RetentionPolicyTests
{
	private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

	[Fact]
	public void Without_rules_every_run_is_kept()
		=> Assert.Empty(RetentionPolicy.KeepAll.ToDelete(Runs(5), Now));

	[Fact]
	public void Keep_last_runs_deletes_older_ones()
		=> Assert.Equal([3, 4], Days(new RetentionPolicy(3, null).ToDelete(Runs(5), Now)));

	[Fact]
	public void Keep_for_deletes_runs_started_before_the_age()
		=> Assert.Equal([3, 4], Days(new RetentionPolicy(null, TimeSpan.FromDays(2.5)).ToDelete(Runs(5), Now)));

	[Fact]
	public void With_both_rules_a_run_is_kept_while_it_meets_either()
	{
		Assert.Equal([4], Days(new RetentionPolicy(4, TimeSpan.FromDays(1.5)).ToDelete(Runs(5), Now)));
		Assert.Equal([4], Days(new RetentionPolicy(2, TimeSpan.FromDays(3.5)).ToDelete(Runs(5), Now)));
	}

	[Fact]
	public void Latest_pinned_and_running_runs_are_never_deleted()
	{
		var runs = Runs(5);
		runs[1] = runs[1] with { Pinned = true };
		runs[2] = runs[2] with { Status = RunStatus.Running };

		Assert.Equal([3, 4], Days(new RetentionPolicy(1, TimeSpan.FromMinutes(1)).ToDelete(runs, Now)));
		Assert.Empty(new RetentionPolicy(1, null).ToDelete(Runs(1), Now));
	}

	// Run i started i days ago, newest first.
	private static RunInfo[] Runs(int count)
		=> [.. Enumerable.Range(0, count).Select(i => new RunInfo(Guid.NewGuid(), "shop", RunStatus.Completed, Now.AddDays(-i), Now.AddDays(-i), false))];

	private static int[] Days(IEnumerable<RunInfo> runs) => [.. runs.Select(r => (int)(Now - r.StartedAt).TotalDays)];
}
