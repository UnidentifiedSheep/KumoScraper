using System.Text;
using Kumo.Abstractions.Failures;
using Kumo.Abstractions.Http;
using Kumo.Abstractions.Pages;
using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;
using Microsoft.Extensions.Time.Testing;

namespace Kumo.Storage.Contracts.Tests;

/// <summary>Behaviour every <see cref="IKumoStore"/> must have.</summary>
public abstract class KumoStoreContract : IAsyncLifetime
{
	private static readonly TimeSpan Lease = TimeSpan.FromMinutes(1);

	protected FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

	protected IKumoStore Store { get; private set; } = null!;

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	protected abstract ValueTask<IKumoStore> CreateStoreAsync(TimeProvider time, TypeRegistry types);

	public async ValueTask InitializeAsync() => Store = await CreateStoreAsync(Time, TypeRegistry.Create([typeof(TestPage), typeof(ImagePage)]));

	public virtual ValueTask DisposeAsync()
	{
		GC.SuppressFinalize(this);
		return ValueTask.CompletedTask;
	}

	[Fact]
	public async Task Run_is_created_running_and_found_as_unfinished()
	{
		var run = await Store.CreateRunAsync("shop", Token);

		Assert.Equal(RunStatus.Running, run.Status);
		Assert.Equal(run, await Store.GetRunAsync(run.Id, Token));
		Assert.Equal(run.Id, (await Store.FindUnfinishedRunAsync("shop", Token))?.Id);
		Assert.Null(await Store.FindUnfinishedRunAsync("other", Token));
	}

	[Fact]
	public async Task Finished_run_is_not_unfinished_and_has_finish_time()
	{
		var run = await Store.CreateRunAsync("shop", Token);

		await Store.SetRunStatusAsync(run.Id, RunStatus.Completed, Token);

		Assert.Null(await Store.FindUnfinishedRunAsync("shop", Token));
		Assert.Equal(Time.GetUtcNow(), (await Store.GetRunAsync(run.Id, Token))?.FinishedAt);
	}

	[Fact]
	public async Task Runs_are_listed_newest_first_with_pin()
	{
		var first = await Store.CreateRunAsync("shop", Token);
		Time.Advance(TimeSpan.FromHours(1));
		var second = await Store.CreateRunAsync("shop", Token);
		await Store.CreateRunAsync("other", Token);

		await Store.SetPinnedAsync(first.Id, true, Token);

		var runs = await Store.ListRunsAsync("shop", Token);
		Assert.Equal([second.Id, first.Id], runs.Select(r => r.Id));
		Assert.True(runs[1].Pinned);
	}

	[Fact]
	public async Task Changing_an_unknown_run_throws()
	{
		await Assert.ThrowsAsync<InvalidOperationException>(
			() => Store.SetRunStatusAsync(Guid.NewGuid(), RunStatus.Completed, Token));
		await Assert.ThrowsAsync<InvalidOperationException>(() => Store.SetPinnedAsync(Guid.NewGuid(), true, Token));
	}

	[Fact]
	public async Task Deleted_run_is_gone()
	{
		var run = await Store.CreateRunAsync("shop", Token);

		await Store.DeleteRunAsync(run.Id, Token);

		Assert.Null(await Store.GetRunAsync(run.Id, Token));
	}

	[Fact]
	public async Task Enqueue_skips_duplicates_per_site_and_run()
	{
		var run = await Store.CreateRunAsync("shop", Token);
		var other = await Store.CreateRunAsync("shop", Token);

		await Enqueue(run.Id, "shop", Get("https://shop.test/a?x=1&y=2"), Get("https://shop.test/a?y=2&x=1#top"));
		await Enqueue(run.Id, "shop", Get("https://SHOP.test:443/a?x=1&y=2"));
		await Enqueue(run.Id, "api", Get("https://shop.test/a?x=1&y=2"));
		await Enqueue(other.Id, "shop", Get("https://shop.test/a?x=1&y=2"));

		Assert.Equal(1, (await Store.CountAsync(run.Id, "shop", Token)).Pending);
		Assert.Equal(1, (await Store.CountAsync(run.Id, "api", Token)).Pending);
		Assert.Equal(1, (await Store.CountAsync(other.Id, "shop", Token)).Pending);
	}

	[Fact]
	public async Task Enqueue_keeps_posts_with_different_bodies()
	{
		var run = await Store.CreateRunAsync("shop", Token);

		await Enqueue(run.Id, "api", Post("cursor=a"), Post("cursor=b"), Post("cursor=a"));

		Assert.Equal(2, (await Store.CountAsync(run.Id, "api", Token)).Pending);
	}

	[Fact]
	public async Task Lease_takes_priority_first_then_fifo()
	{
		var run = await Store.CreateRunAsync("shop", Token);
		await Enqueue(
			run.Id,
			"shop",
			Get("https://shop.test/1"),
			Get("https://shop.test/2") with { Priority = 10 },
			Get("https://shop.test/3"));

		var leased = await Store.LeaseAsync(run.Id, "shop", 2, Lease, Token);

		Assert.Equal(["https://shop.test/2", "https://shop.test/1"], leased.Select(r => r.Request.Url.ToString()));
		Assert.All(leased, r => Assert.Equal(RequestStatus.Leased, r.Status));
		Assert.All(leased, r => Assert.Equal(1, r.Attempts));
	}

	[Fact]
	public async Task Lease_takes_the_deepest_after_the_priority()
	{
		var run = await Store.CreateRunAsync("shop", Token);
		await using (var tx = await Store.BeginAsync(run.Id, Token))
		{
			await tx.EnqueueAsync(
				"shop",
				[
					new NewRequest(Get("https://shop.test/list")),
					new NewRequest(Get("https://shop.test/card"), Depth: 1),
					new NewRequest(Get("https://shop.test/image"), Depth: 2),
					new NewRequest(Get("https://shop.test/urgent") with { Priority = 1 }),
					new NewRequest(Get("https://shop.test/other-image"), Depth: 2),
				],
				Token);
			await tx.CommitAsync(Token);
		}

		var leased = await Store.LeaseAsync(run.Id, "shop", 5, Lease, Token);

		Assert.Equal(
			["https://shop.test/urgent", "https://shop.test/image", "https://shop.test/other-image", "https://shop.test/card", "https://shop.test/list"],
			leased.Select(r => r.Request.Url.ToString()));
		Assert.Equal([0, 2, 2, 1, 0], leased.Select(r => r.Depth));
	}

	[Fact]
	public async Task Leased_requests_are_not_leased_again_until_the_lease_expires()
	{
		var run = await Store.CreateRunAsync("shop", Token);
		await Enqueue(run.Id, "shop", Get("https://shop.test/1"));

		Assert.Single(await Store.LeaseAsync(run.Id, "shop", 10, Lease, Token));
		Assert.Empty(await Store.LeaseAsync(run.Id, "shop", 10, Lease, Token));

		Time.Advance(Lease);

		var again = Assert.Single(await Store.LeaseAsync(run.Id, "shop", 10, Lease, Token));
		Assert.Equal(2, again.Attempts);
	}

	[Fact]
	public async Task Lease_keeps_request_data_and_parent()
	{
		var run = await Store.CreateRunAsync("shop", Token);
		var parent = new EntryRef("shop:ListingPage", 7);
		var request = Post("q=filter") with { Priority = 3 };

		await using (var tx = await Store.BeginAsync(run.Id, Token))
		{
			await tx.EnqueueAsync("api", [new NewRequest(request, parent)], Token);
			await tx.CommitAsync(Token);
		}

		var leased = Assert.Single(await Store.LeaseAsync(run.Id, "api", 1, Lease, Token));
		Assert.Equal(parent, leased.Parent);
		Assert.Equal(typeof(TestPage), leased.Request.PageType);
		Assert.Equal("POST", leased.Request.Method);
		Assert.Equal("q=filter", Encoding.UTF8.GetString(leased.Request.Body.Span));
		Assert.Equal("application/x-www-form-urlencoded", leased.Request.Headers?["Content-Type"]);
		Assert.Equal(3, leased.Request.Priority);
	}

	[Fact]
	public async Task Retry_waits_until_the_given_time()
	{
		var run = await Store.CreateRunAsync("shop", Token);
		await Enqueue(run.Id, "shop", Get("https://shop.test/1"));
		var leased = Assert.Single(await Store.LeaseAsync(run.Id, "shop", 1, Lease, Token));

		await Do(run.Id, tx => tx.RetryAsync(leased.Id, Time.GetUtcNow().AddMinutes(5), "maintenance", Token));

		Assert.Empty(await Store.LeaseAsync(run.Id, "shop", 1, Lease, Token));
		Time.Advance(TimeSpan.FromMinutes(5));
		var again = Assert.Single(await Store.LeaseAsync(run.Id, "shop", 1, Lease, Token));
		Assert.Equal("maintenance", again.LastError);
	}

	[Fact]
	public async Task Block_waits_like_a_retry_but_does_not_use_up_an_attempt()
	{
		var run = await Store.CreateRunAsync("shop", Token);
		await Enqueue(run.Id, "shop", Get("https://shop.test/1"));
		var first = Assert.Single(await Store.LeaseAsync(run.Id, "shop", 1, Lease, Token));

		await Do(run.Id, tx => tx.BlockAsync(first.Id, Time.GetUtcNow().AddSeconds(5), "403 rate limit", Token));

		Assert.Empty(await Store.LeaseAsync(run.Id, "shop", 1, Lease, Token));
		Time.Advance(TimeSpan.FromSeconds(5));
		var again = Assert.Single(await Store.LeaseAsync(run.Id, "shop", 1, Lease, Token));
		Assert.Equal(1, again.Attempts);
		Assert.Equal(1, again.Blocks);
		Assert.Equal("403 rate limit", again.LastError);
	}

	[Fact]
	public async Task Released_lease_is_due_again_without_using_up_an_attempt()
	{
		var run = await Store.CreateRunAsync("shop", Token);
		await Enqueue(run.Id, "shop", Get("https://shop.test/1"));
		var leased = Assert.Single(await Store.LeaseAsync(run.Id, "shop", 1, Lease, Token));

		await Do(run.Id, tx => tx.ReleaseAsync(leased.Id, leased.LeasedUntil!.Value, Token));

		var again = Assert.Single(await Store.LeaseAsync(run.Id, "shop", 1, Lease, Token));
		Assert.Equal(1, again.Attempts);
	}

	[Fact]
	public async Task Release_of_a_lease_that_was_given_out_again_does_nothing()
	{
		var run = await Store.CreateRunAsync("shop", Token);
		await Enqueue(run.Id, "shop", Get("https://shop.test/1"));
		var first = Assert.Single(await Store.LeaseAsync(run.Id, "shop", 1, Lease, Token));
		Time.Advance(Lease);
		var second = Assert.Single(await Store.LeaseAsync(run.Id, "shop", 1, Lease, Token));

		await Do(run.Id, tx => tx.ReleaseAsync(first.Id, first.LeasedUntil!.Value, Token));

		Assert.Empty(await Store.LeaseAsync(run.Id, "shop", 1, Lease, Token));
		Assert.Equal(2, second.Attempts);
	}

	[Fact]
	public async Task Counts_tell_the_waiting_from_the_ready_and_when_the_next_is_due()
	{
		var run = await Store.CreateRunAsync("shop", Token);
		await Enqueue(run.Id, "shop", Get("https://shop.test/1"), Get("https://shop.test/2"), Get("https://shop.test/3"));
		var leased = await Store.LeaseAsync(run.Id, "shop", 2, Lease, Token);

		await Do(run.Id, async tx =>
		{
			await tx.RetryAsync(leased[0].Id, Time.GetUtcNow().AddMinutes(2), "country restriction", Token);
			await tx.BlockAsync(leased[1].Id, Time.GetUtcNow().AddMinutes(1), "429", Token);
		});
		var counts = await Store.CountAsync(run.Id, "shop", Token);

		Assert.Equal((3, 2, 1), (counts.Pending, counts.Waiting, counts.Ready));
		Assert.Equal(Time.GetUtcNow().AddMinutes(1), counts.NextAttemptAt);
		Time.Advance(TimeSpan.FromMinutes(5));
		Assert.Equal((0, null), ((await Store.CountAsync(run.Id, "shop", Token)).Waiting, (await Store.CountAsync(run.Id, "shop", Token)).NextAttemptAt));
	}

	[Fact]
	public async Task Requests_are_counted_by_page_type()
	{
		var run = await Store.CreateRunAsync("shop", Token);
		await Enqueue(run.Id, "shop", Get("https://shop.test/1"), Request.Get<ImagePage>("https://shop.test/1.jpg"), Request.Get<ImagePage>("https://shop.test/2.jpg"));
		var leased = Assert.Single(await Store.LeaseAsync(run.Id, "shop", 1, Lease, Token));
		await Do(run.Id, tx => tx.CompleteAsync(leased.Id, Token));

		var counts = await Store.CountByPageTypeAsync(run.Id, "shop", Token);

		var types = TypeRegistry.Create([typeof(TestPage), typeof(ImagePage)]);
		Assert.Equal((1, 0), (counts[types.NameOf(typeof(TestPage))].Done, counts[types.NameOf(typeof(TestPage))].Pending));
		Assert.Equal((0, 2), (counts[types.NameOf(typeof(ImagePage))].Done, counts[types.NameOf(typeof(ImagePage))].Pending));
	}

	[Fact]
	public async Task Reasons_are_counted_for_rejected_failed_and_waiting_requests_most_first()
	{
		var run = await Store.CreateRunAsync("shop", Token);
		await Enqueue(run.Id, "shop", [.. Enumerable.Range(1, 5).Select(i => Get($"https://shop.test/{i}"))]);
		var leased = await Store.LeaseAsync(run.Id, "shop", 5, Lease, Token);

		await Do(run.Id, async tx =>
		{
			await tx.RejectAsync(leased[0].Id, "404", Token);
			await tx.RejectAsync(leased[1].Id, "404", Token);
			await tx.FailAsync(leased[2].Id, "timeout", Token);
			await tx.RetryAsync(leased[3].Id, Time.GetUtcNow().AddMinutes(1), "country restriction", Token);
			await tx.CompleteAsync(leased[4].Id, Token);
		});
		var reasons = await Store.CountReasonsAsync(run.Id, "shop", 10, Token);

		Assert.Equal(new ReasonCount(RequestStatus.Rejected, "404", 2), reasons[0]);
		Assert.Equal(
			[new ReasonCount(RequestStatus.Pending, "country restriction", 1), new ReasonCount(RequestStatus.Failed, "timeout", 1)],
			reasons.Skip(1).OrderBy(r => r.Reason, StringComparer.Ordinal));
	}

	[Fact]
	public async Task A_restarted_request_comes_back_as_new()
	{
		var run = await Store.CreateRunAsync("shop", Token);
		await Enqueue(run.Id, "shop", Get("https://shop.test/1"));
		var first = Assert.Single(await Store.LeaseAsync(run.Id, "shop", 1, Lease, Token));
		await Do(run.Id, tx => tx.RejectAsync(first.Id, "404", Token));

		await Do(run.Id, tx => tx.RestartAsync(first.Id, Time.GetUtcNow(), Token));

		var again = Assert.Single(await Store.LeaseAsync(run.Id, "shop", 1, Lease, Token));
		Assert.Equal((first.Id, 1, 0, null), (again.Id, again.Attempts, again.Errors, again.LastError));
		await Assert.ThrowsAnyAsync<Exception>(() => Do(run.Id, tx => tx.RestartAsync(again.Id, Time.GetUtcNow(), Token)));
	}

	[Fact]
	public async Task Finished_requests_are_counted_and_never_leased()
	{
		var run = await Store.CreateRunAsync("shop", Token);
		await Enqueue(
			run.Id,
			"shop",
			Get("https://shop.test/1"),
			Get("https://shop.test/2"),
			Get("https://shop.test/3"),
			Get("https://shop.test/4"));
		var leased = await Store.LeaseAsync(run.Id, "shop", 3, Lease, Token);

		await Do(run.Id, async tx =>
		{
			await tx.CompleteAsync(leased[0].Id, Token);
			await tx.RejectAsync(leased[1].Id, "soft 404", Token);
			await tx.FailAsync(leased[2].Id, "timeout", Token);
		});
		Time.Advance(Lease);

		Assert.Equal(new QueueCounts(1, 0, 1, 1, 1), await Store.CountAsync(run.Id, "shop", Token));
		Assert.Equal("https://shop.test/4", Assert.Single(await Store.LeaseAsync(run.Id, "shop", 10, Lease, Token)).Request.Url.ToString());
		Assert.False((await Store.CountAsync(run.Id, "shop", Token)).IsIdle);
	}

	[Fact]
	public async Task Requests_are_listed_by_status_with_reasons()
	{
		var run = await Store.CreateRunAsync("shop", Token);
		await Enqueue(run.Id, "shop", Get("https://shop.test/1"), Get("https://shop.test/2"), Get("https://shop.test/3"));
		var leased = await Store.LeaseAsync(run.Id, "shop", 2, Lease, Token);

		await Do(run.Id, async tx =>
		{
			await tx.FailAsync(leased[0].Id, "HTTP 403", Token);
			await tx.FailAsync(leased[1].Id, "timeout", Token);
		});

		var failed = await Store.ListRequestsAsync(run.Id, "shop", RequestStatus.Failed, 10, Token);
		Assert.Equal(["HTTP 403", "timeout"], failed.Select(r => r.LastError));
		Assert.Equal(["https://shop.test/1", "https://shop.test/2"], failed.Select(r => r.Request.Url.ToString()));
		Assert.Single(await Store.ListRequestsAsync(run.Id, "shop", RequestStatus.Pending, 10, Token));
		Assert.Single(await Store.ListRequestsAsync(run.Id, "shop", RequestStatus.Failed, 1, Token));
	}

	[Fact]
	public async Task Enqueue_rejects_relative_urls()
	{
		var run = await Store.CreateRunAsync("shop", Token);
		await using var tx = await Store.BeginAsync(run.Id, Token);

		await Assert.ThrowsAsync<ArgumentException>(
			() => tx.EnqueueAsync("shop", [new NewRequest(Request.Get<TestPage>("/relative"))], Token));
	}

	[Fact]
	public async Task Enqueue_of_an_unregistered_page_type_writes_nothing()
	{
		var run = await Store.CreateRunAsync("shop", Token);

		await Assert.ThrowsAsync<InvalidOperationException>(() => Enqueue(
			run.Id,
			"shop",
			Get("https://shop.test/1"),
			Request.Get<UnregisteredPage>("https://shop.test/2")));

		Assert.Equal(0, (await Store.CountAsync(run.Id, "shop", Token)).Pending);
	}

	[Fact]
	public async Task Journal_numbers_entries_per_stage_from_one()
	{
		var run = await Store.CreateRunAsync("shop", Token);

		await Append(run.Id, "pages", "a", "b", "c");
		await Append(run.Id, "products", "x");

		Assert.Equal(3, await Store.LastSeqAsync(run.Id, "pages", Token));
		Assert.Equal(1, await Store.LastSeqAsync(run.Id, "products", Token));
		Assert.Equal(0, await Store.LastSeqAsync(run.Id, "empty", Token));

		var entries = await Store.ReadAsync(run.Id, "pages", 1, 10, Partition.All, Token);
		Assert.Equal([2L, 3L], entries.Select(e => e.Seq));
		Assert.Equal(["b", "c"], entries.Select(e => Encoding.UTF8.GetString(e.Payload.Span)));
	}

	[Fact]
	public async Task Journal_reads_by_limit_and_partition()
	{
		var run = await Store.CreateRunAsync("shop", Token);
		await Append(run.Id, "pages", "1", "2", "3", "4", "5", "6");

		var first = await Store.ReadAsync(run.Id, "pages", 0, 2, Partition.All, Token);
		var odd = await Store.ReadAsync(run.Id, "pages", 0, 10, new Partition(1, 2), Token);
		var evenAfter2 = await Store.ReadAsync(run.Id, "pages", 2, 10, new Partition(0, 2), Token);

		Assert.Equal([1L, 2L], first.Select(e => e.Seq));
		Assert.Equal([1L, 3L, 5L], odd.Select(e => e.Seq));
		Assert.Equal([4L, 6L], evenAfter2.Select(e => e.Seq));
	}

	[Fact]
	public async Task Journal_keeps_type_and_parent()
	{
		var run = await Store.CreateRunAsync("shop", Token);
		var parent = new EntryRef("shop:ListingPage", 4);

		await Do(run.Id, tx => tx.AppendAsync("products", [new NewJournalEntry("shop.product", "{}"u8.ToArray(), parent)], Token));

		var entry = Assert.Single(await Store.ReadAsync(run.Id, "products", 0, 10, Partition.All, Token));
		Assert.Equal("shop.product", entry.Type);
		Assert.Equal(parent, entry.Parent);
	}

	[Fact]
	public async Task Offsets_are_per_consumer_and_partition()
	{
		var run = await Store.CreateRunAsync("shop", Token);

		await Do(run.Id, async tx =>
		{
			await tx.CommitOffsetAsync("parser", 0, 5, Token);
			await tx.CommitOffsetAsync("parser", 1, 7, Token);
		});

		Assert.Equal(5, await Store.GetOffsetAsync(run.Id, "parser", 0, Token));
		Assert.Equal(7, await Store.GetOffsetAsync(run.Id, "parser", 1, Token));
		Assert.Equal(0, await Store.GetOffsetAsync(run.Id, "sink", 0, Token));
	}

	[Fact]
	public async Task Offsets_of_a_consumer_are_read_by_partition_at_once()
	{
		var run = await Store.CreateRunAsync("shop", Token);
		Assert.Empty(await Store.GetOffsetsAsync(run.Id, "parser", Token));

		await Do(run.Id, async tx =>
		{
			await tx.CommitOffsetAsync("parser", 0, 4, Token);
			await tx.CommitOffsetAsync("parser", 1, 0, Token);
			await tx.CommitOffsetAsync("sink", 0, 9, Token);
		});

		var offsets = await Store.GetOffsetsAsync(run.Id, "parser", Token);
		Assert.Equal(new Dictionary<int, long> { [0] = 4, [1] = 0 }, offsets);
	}

	[Fact]
	public async Task Transaction_applies_everything_on_commit()
	{
		var run = await Store.CreateRunAsync("shop", Token);
		await Append(run.Id, "pages", "listing");

		await Do(run.Id, async tx =>
		{
			await tx.EnqueueAsync("shop", [new NewRequest(Get("https://shop.test/p/1"), new EntryRef("pages", 1))], Token);
			await tx.AppendAsync("links", [Entry("p/1")], Token);
			await tx.CommitOffsetAsync("navigator", 0, 1, Token);
		});

		Assert.Equal(1, (await Store.CountAsync(run.Id, "shop", Token)).Pending);
		Assert.Equal(1, await Store.LastSeqAsync(run.Id, "links", Token));
		Assert.Equal(1, await Store.GetOffsetAsync(run.Id, "navigator", 0, Token));
	}

	[Fact]
	public async Task Transaction_without_commit_changes_nothing()
	{
		var run = await Store.CreateRunAsync("shop", Token);

		await using (var tx = await Store.BeginAsync(run.Id, Token))
		{
			await tx.EnqueueAsync("shop", [new NewRequest(Get("https://shop.test/p/1"))], Token);
			await tx.AppendAsync("links", [Entry("p/1")], Token);
			await tx.CommitOffsetAsync("navigator", 0, 1, Token);
		}

		Assert.Equal(0, (await Store.CountAsync(run.Id, "shop", Token)).Pending);
		Assert.Equal(0, await Store.LastSeqAsync(run.Id, "links", Token));
		Assert.Equal(0, await Store.GetOffsetAsync(run.Id, "navigator", 0, Token));
	}

	[Fact]
	public async Task Failed_commit_changes_nothing()
	{
		var run = await Store.CreateRunAsync("shop", Token);
		await Enqueue(run.Id, "shop", Get("https://shop.test/1"));
		var leased = Assert.Single(await Store.LeaseAsync(run.Id, "shop", 1, Lease, Token));
		await Do(run.Id, tx => tx.CompleteAsync(leased.Id, Token));

		await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Do(run.Id, async tx =>
		{
			await tx.AppendAsync("pages", [Entry("page")], Token);
			await tx.CompleteAsync(leased.Id, Token);
		}));

		Assert.Equal(0, await Store.LastSeqAsync(run.Id, "pages", Token));
	}

	[Fact]
	public async Task Failures_are_recorded_in_a_transaction_and_listed_oldest_first()
	{
		var run = await Store.CreateRunAsync("shop", Token);
		var other = await Store.CreateRunAsync("shop", Token);

		await Do(run.Id, tx => tx.RecordFailureAsync(new NewFailure(FailureKind.Entry, FailureAction.Skip, "parser", "boom", Seq: 7), Token));
		await Do(run.Id, tx => tx.RecordFailureAsync(new NewFailure(FailureKind.Request, FailureAction.Stop, "shop", "down", RequestId: 3), Token));
		await Do(other.Id, tx => tx.RecordFailureAsync(new NewFailure(FailureKind.Read, FailureAction.Skip, "runner", "other"), Token));
		await using (var tx = await Store.BeginAsync(run.Id, Token))
			await tx.RecordFailureAsync(new NewFailure(FailureKind.Entry, FailureAction.Skip, "parser", "rolled back"), Token);

		var failures = await Store.ListFailuresAsync(run.Id, 10, Token);
		Assert.Equal(["boom", "down"], failures.Select(f => f.Error));
		Assert.Equal(
			(FailureKind.Entry, FailureAction.Skip, "parser", 7L, (long?)null),
			(failures[0].Kind, failures[0].Action, failures[0].Stage, failures[0].Seq!.Value, failures[0].RequestId));
		Assert.Equal((FailureKind.Request, FailureAction.Stop, (long?)null, 3L), (failures[1].Kind, failures[1].Action, failures[1].Seq, failures[1].RequestId!.Value));
		Assert.Equal(Time.GetUtcNow(), failures[0].At);
		Assert.Single(await Store.ListFailuresAsync(run.Id, 1, Token));
	}

	[Fact]
	public async Task Failures_are_counted_by_stage_and_kind()
	{
		var run = await Store.CreateRunAsync("shop", Token);
		await Do(run.Id, async tx =>
		{
			await tx.RecordFailureAsync(new NewFailure(FailureKind.Entry, FailureAction.Skip, "parser", "a"), Token);
			await tx.RecordFailureAsync(new NewFailure(FailureKind.Entry, FailureAction.Skip, "parser", "b"), Token);
			await tx.RecordFailureAsync(new NewFailure(FailureKind.Request, FailureAction.Skip, "shop", "c"), Token);
		});

		var counts = await Store.CountFailuresAsync(run.Id, Token);

		Assert.Equal(
			[new FailureCount("parser", FailureKind.Entry, FailureAction.Skip, 2), new FailureCount("shop", FailureKind.Request, FailureAction.Skip, 1)],
			counts.OrderBy(c => c.Stage));
	}

	[Fact]
	public async Task Reset_step_deletes_only_its_journal_offsets_and_failures()
	{
		var run = await Store.CreateRunAsync("shop", Token);
		await Append(run.Id, "parser", "a", "b");
		await Append(run.Id, "pages", "p");
		await Do(run.Id, async tx =>
		{
			await tx.CommitOffsetAsync("parser", 0, 1, Token);
			await tx.CommitOffsetAsync("parser", 1, 0, Token);
			await tx.CommitOffsetAsync("sink", 0, 2, Token);
			await tx.RecordFailureAsync(new NewFailure(FailureKind.Entry, FailureAction.Skip, "parser", "boom"), Token);
			await tx.RecordFailureAsync(new NewFailure(FailureKind.Entry, FailureAction.Skip, "sink", "down"), Token);
		});

		await Do(run.Id, tx => tx.ResetStepAsync("parser", Token));

		Assert.Equal(0, await Store.LastSeqAsync(run.Id, "parser", Token));
		Assert.Empty(await Store.GetOffsetsAsync(run.Id, "parser", Token));
		Assert.Equal("down", Assert.Single(await Store.ListFailuresAsync(run.Id, 10, Token)).Error);
		Assert.Equal(1, await Store.LastSeqAsync(run.Id, "pages", Token));
		Assert.Equal(2, await Store.GetOffsetAsync(run.Id, "sink", 0, Token));
	}

	[Fact]
	public async Task Requeue_counts_an_error_not_an_attempt()
	{
		var run = await Store.CreateRunAsync("shop", Token);
		await Enqueue(run.Id, "shop", Get("https://shop.test/1"));
		var leased = Assert.Single(await Store.LeaseAsync(run.Id, "shop", 1, Lease, Token));

		await Do(run.Id, tx => tx.RequeueAsync(leased.Id, Time.GetUtcNow().AddSeconds(30), "storage blinked", Token));

		var queued = Assert.Single(await Store.ListRequestsAsync(run.Id, "shop", RequestStatus.Pending, 10, Token));
		Assert.Equal((0, 1, "storage blinked"), (queued.Attempts, queued.Errors, queued.LastError));
		Assert.Empty(await Store.LeaseAsync(run.Id, "shop", 1, Lease, Token));
		Time.Advance(TimeSpan.FromSeconds(30));
		Assert.Equal(1, Assert.Single(await Store.LeaseAsync(run.Id, "shop", 1, Lease, Token)).Errors);
	}

	[Fact]
	public async Task Run_status_changes_only_from_the_expected_one()
	{
		var run = await Store.CreateRunAsync("shop", Token);
		await Store.SetRunStatusAsync(run.Id, RunStatus.Completed, Token);

		var stale = false;
		await Do(run.Id, async tx => stale = await tx.ChangeRunStatusAsync(RunStatus.Cancelled, RunStatus.Running, Token));
		var changed = false;
		await Do(run.Id, async tx => changed = await tx.ChangeRunStatusAsync(RunStatus.Completed, RunStatus.Running, Token));

		Assert.False(stale);
		Assert.True(changed);
		var now = await Store.GetRunAsync(run.Id, Token);
		Assert.Equal((RunStatus.Running, (DateTimeOffset?)null), (now!.Status, now.FinishedAt));
	}

	[Fact]
	public async Task Incompatible_mark_stays_until_the_run_is_resumed()
	{
		var run = await Store.CreateRunAsync("shop", Token);
		await Store.SetRunStatusAsync(run.Id, RunStatus.Failed, Token);

		await Store.MarkIncompatibleAsync(run.Id, Token);
		Assert.True((await Store.GetRunAsync(run.Id, Token))!.Incompatible);
		Assert.True(Assert.Single(await Store.ListRunsAsync("shop", Token)).Incompatible);

		await Do(run.Id, tx => tx.ChangeRunStatusAsync(RunStatus.Failed, RunStatus.Running, Token));
		Assert.False((await Store.GetRunAsync(run.Id, Token))!.Incompatible);
	}

	[Fact]
	public async Task A_run_keeps_its_definition_until_a_transaction_replaces_it()
	{
		var plain = await Store.CreateRunAsync("shop", Token);
		var run = await Store.CreateRunAsync("shop", """{"steps":["a"]}""", Token);

		await using (var tx = await Store.BeginAsync(run.Id, Token))
		{
			await tx.SetDefinitionAsync("""{"steps":["a","b"]}""", Token);
			await tx.CommitAsync(Token);
		}

		Assert.Null((await Store.GetRunAsync(plain.Id, Token))!.Definition);
		Assert.Equal("""{"steps":["a","b"]}""", (await Store.GetRunAsync(run.Id, Token))!.Definition);
		Assert.Equal("""{"steps":["a"]}""", run.Definition);
	}

	[Fact]
	public async Task Retention_check_is_kept_per_pipeline()
	{
		Assert.Null(await Store.GetRetentionCheckAsync("shop", Token));

		await Store.SetRetentionCheckAsync("shop", Time.GetUtcNow(), Token);
		Time.Advance(TimeSpan.FromHours(1));
		await Store.SetRetentionCheckAsync("shop", Time.GetUtcNow(), Token);

		Assert.Equal(Time.GetUtcNow(), await Store.GetRetentionCheckAsync("shop", Token));
		Assert.Null(await Store.GetRetentionCheckAsync("other", Token));
	}

	[Fact]
	public async Task Deleted_run_takes_all_its_rows_past_one_batch()
	{
		var run = await Store.CreateRunAsync("shop", Token);
		var other = await Store.CreateRunAsync("shop", Token);
		await Append(run.Id, "pages", [.. Enumerable.Range(0, 2500).Select(i => $"p{i}")]);
		await Enqueue(run.Id, "shop", [.. Enumerable.Range(0, 1200).Select(i => Get($"https://shop.test/{i}"))]);
		await Append(other.Id, "pages", "kept");

		await Store.DeleteRunAsync(run.Id, Token);

		Assert.Equal(0, await Store.LastSeqAsync(run.Id, "pages", Token));
		Assert.Equal(new QueueCounts(0, 0, 0, 0, 0), await Store.CountAsync(run.Id, "shop", Token));
		Assert.Null(await Store.GetRunAsync(run.Id, Token));
		Assert.Equal(1, await Store.LastSeqAsync(other.Id, "pages", Token));
	}

	[Fact]
	public async Task Deleted_run_takes_its_failures()
	{
		var run = await Store.CreateRunAsync("shop", Token);
		await Do(run.Id, tx => tx.RecordFailureAsync(new NewFailure(FailureKind.Entry, FailureAction.Skip, "parser", "boom"), Token));

		await Store.DeleteRunAsync(run.Id, Token);

		Assert.Empty(await Store.ListFailuresAsync(run.Id, 10, Token));
	}

	private static Request Get(string url) => Request.Get<TestPage>(url);

	private static Request Post(string body)
		=> Request.Post<TestPage>("https://shop.test/api", Encoding.UTF8.GetBytes(body), "application/x-www-form-urlencoded");

	private static NewJournalEntry Entry(string payload) => new("text", Encoding.UTF8.GetBytes(payload));

	private Task Enqueue(Guid runId, string site, params Request[] requests)
		=> Do(runId, tx => tx.EnqueueAsync(site, requests.Select(r => new NewRequest(r)), Token));

	private Task Append(Guid runId, string stage, params string[] payloads)
		=> Do(runId, tx => tx.AppendAsync(stage, payloads.Select(Entry), Token));

	private async Task Do(Guid runId, Func<IKumoTransaction, Task> action)
	{
		var tx = await Store.BeginAsync(runId, Token);
		await using (tx)
		{
			await action(tx);
			await tx.CommitAsync(Token);
		}
	}

	private sealed class TestPage : Page;

	private sealed class UnregisteredPage : Page;

	private sealed class ImagePage : Page;
}
