using Kumo.Abstractions.Failures;
using Kumo.Abstractions.Http;
using Kumo.Abstractions.Pages;
using Kumo.Abstractions.Serialization;
using Kumo.Failures;

namespace Kumo.Tests.Failures;

public sealed class DefaultKumoExceptionHandlerTests
{
	private static readonly DefaultKumoExceptionHandler Handler = new(new DefaultKumoExceptionHandlerOptions
	{
		SinkRetries = 3,
		SinkFirstDelay = TimeSpan.FromSeconds(1),
		RequestFirstDelay = TimeSpan.FromSeconds(30),
		RequestMaxDelay = TimeSpan.FromMinutes(1),
		RequestRetries = 2,
		ReadRetries = 10,
		ReadFirstDelay = TimeSpan.FromSeconds(1),
		ReadMaxDelay = TimeSpan.FromSeconds(5),
	});

	[Theory]
	[InlineData(StageRole.Processor, 1)]
	[InlineData(StageRole.Navigator, 1)]
	[InlineData(StageRole.StartFrom, 7)]
	public async Task Bad_entries_of_steps_that_read_pages_are_skipped(StageRole role, int attempt)
		=> Assert.Equal(FailureDecision.Skip, await DecideAsync(FailureKind.Entry, role, attempt));

	[Theory]
	[InlineData(1, 1)]
	[InlineData(2, 2)]
	[InlineData(3, 4)]
	public async Task Sink_is_retried_with_doubling_delays(int attempt, int seconds)
		=> Assert.Equal(FailureDecision.Retry(TimeSpan.FromSeconds(seconds)), await DecideAsync(FailureKind.Entry, StageRole.Sink, attempt));

	[Fact]
	public async Task Sink_that_keeps_failing_stops_the_run()
		=> Assert.Equal(FailureDecision.Stop, await DecideAsync(FailureKind.Entry, StageRole.Sink, 4));

	[Fact]
	public async Task Request_errors_are_retried_with_capped_doubling_delays_then_skipped()
	{
		Assert.Equal(FailureDecision.Retry(TimeSpan.FromSeconds(30)), await DecideAsync(FailureKind.Request, StageRole.Site, 1));
		Assert.Equal(FailureDecision.Retry(TimeSpan.FromMinutes(1)), await DecideAsync(FailureKind.Request, StageRole.Site, 2));
		Assert.Equal(FailureDecision.Skip, await DecideAsync(FailureKind.Request, StageRole.Site, 3));
	}

	[Theory]
	[InlineData(1, 1)]
	[InlineData(3, 4)]
	[InlineData(10, 5)]
	public async Task Read_is_retried_with_capped_doubling_delays(int attempt, int seconds)
		=> Assert.Equal(FailureDecision.Retry(TimeSpan.FromSeconds(seconds)), await DecideAsync(FailureKind.Read, StageRole.Runner, attempt));

	[Fact]
	public async Task Read_that_keeps_failing_stops_the_run()
		=> Assert.Equal(FailureDecision.Stop, await DecideAsync(FailureKind.Read, StageRole.Site, 11));

	[Theory]
	[InlineData(FailureKind.Entry, StageRole.Processor)]
	[InlineData(FailureKind.Read, StageRole.Site)]
	public async Task Unreadable_record_stops_the_run_at_once(FailureKind kind, StageRole role)
		=> Assert.Equal(
			FailureDecision.Stop,
			await Handler.HandleAsync(
				new KumoFailure(kind, role, Guid.NewGuid(), "test", "stage", new JournalFormatException("old format"), 1),
				TestContext.Current.CancellationToken));

	[Fact]
	public async Task A_site_with_no_live_proxy_stops_the_run_at_once()
		=> Assert.Equal(
			FailureDecision.Stop,
			await Handler.HandleAsync(
				new KumoFailure(FailureKind.Request, StageRole.Site, Guid.NewGuid(), "test", "shop", new NoLiveProxyException("shop", 3), 1),
				TestContext.Current.CancellationToken));

	[Fact]
	public async Task A_page_whose_body_was_not_stored_is_skipped_even_by_a_sink()
		=> Assert.Equal(
			FailureDecision.Skip,
			await Handler.HandleAsync(
				new KumoFailure(FailureKind.Entry, StageRole.Sink, Guid.NewGuid(), "test", "images", new BodyNotStoredException("ImagePage", 7), 1),
				TestContext.Current.CancellationToken));

	private static async Task<FailureDecision> DecideAsync(FailureKind kind, StageRole role, int attempt)
		=> await Handler.HandleAsync(
			new KumoFailure(kind, role, Guid.NewGuid(), "test", "stage", new InvalidOperationException("boom"), attempt),
			TestContext.Current.CancellationToken);
}
