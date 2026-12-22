using Kumo.Abstractions.Http;
using Kumo.Abstractions.Pages;
using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;
using Kumo.Fetching;
using Kumo.Fetching.Verdicts;
using Kumo.Pages.Html;
using Kumo.Storage.EntityFramework;
using Kumo.Storage.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Kumo.Tests.Fetching;

/// <summary>A site fetcher over a fake HTTP handler, SQLite in memory and a fake clock.</summary>
internal sealed class FetchingBench : IAsyncDisposable
{
	public const string Site = "shop";

	private ServiceProvider _services = null!;
	private HttpClient _client = null!;
	private DomainRateLimiter _limiter = null!;

	public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

	public FakeHttp Http { get; } = new();

	public SiteOptions Options { get; } = new(Site);

	public DomainRateLimiterOptions LimiterOptions { get; } = new() { MinDelay = TimeSpan.Zero, MaxConcurrencyPerHost = 8 };

	public TypeRegistry Types { get; } = TypeRegistry.Create([typeof(ListingPage), typeof(ProductPage)]);

	public IKumoStore Store { get; private set; } = null!;

	public IRawStore Raw { get; private set; } = null!;

	public SiteFetcher Fetcher { get; private set; } = null!;

	public PageLoader Loader { get; private set; } = null!;

	public DomainRateLimiter Limiter => _limiter;

	public Guid RunId { get; private set; }

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	public static async Task<FetchingBench> CreateAsync(Action<FetchingBench>? configure = null)
	{
		var bench = new FetchingBench();
		configure?.Invoke(bench);

		bench._services = new ServiceCollection()
			.AddSingleton<TimeProvider>(bench.Time)
			.AddSingleton(bench.Types)
			.AddKumoSqliteInMemory()
			.AddKumoFetching()
			.BuildServiceProvider();
		await bench._services.MigrateKumoAsync(Token);

		bench.Store = bench._services.GetRequiredService<IKumoStore>();
		bench.Raw = bench._services.GetRequiredService<IRawStore>();
		bench._client = new HttpClient(bench.Http);
		bench._limiter = new DomainRateLimiter(bench.LimiterOptions, bench.Time);
		bench.Fetcher = new SiteFetcher(
			bench.Options,
			new HttpFetcher(bench._client, bench.Options, bench.Time),
			ResponseClassifiers.Create(bench._services, bench.Options),
			bench._limiter,
			SiteComponents.Create<IRetryStrategy>(bench._services, bench.Options, bench.Options.RetryStrategy),
			bench._services.GetRequiredService<VerdictDispatcher>(),
			bench.Store,
			bench.Time);
		bench.Loader = new PageLoader(bench.Store, bench.Raw, bench.Types);
		bench.RunId = (await bench.Store.CreateRunAsync("test", Token)).Id;
		return bench;
	}

	public async Task EnqueueAsync(Request request, EntryRef? parent = null)
	{
		await using var tx = await Store.BeginAsync(RunId, Token);
		await tx.EnqueueAsync(Site, [new NewRequest(request, parent)], Token);
		await tx.CommitAsync(Token);
	}

	public Task<int> ProcessDueAsync() => Fetcher.ProcessDueAsync(RunId, Token);

	public Task<QueueCounts> CountsAsync() => Store.CountAsync(RunId, Site, Token);

	public Task<IReadOnlyList<JournalEntry>> PagesAsync<TPage>()
		=> Store.ReadAsync(RunId, PageJournal.StageOf(Types, Site, typeof(TPage)), 0, 100, Partition.All, Token);

	public async Task<QueuedRequest> OnlyRequestAsync(RequestStatus status)
		=> Assert.Single(await Store.ListRequestsAsync(RunId, Site, status, 10, Token));

	/// <summary>Moves the fake clock until the task finishes, for code that waits on timers.</summary>
	public async Task<T> AdvanceUntilAsync<T>(Task<T> task, TimeSpan step)
	{
		while (!task.IsCompleted)
		{
			Time.Advance(step);
			await Task.Delay(5, Token);
		}

		return await task;
	}

	public async ValueTask DisposeAsync()
	{
		_client.Dispose();
		_limiter.Dispose();
		await _services.DisposeAsync();
	}

	public sealed class ListingPage : HtmlPage;

	public sealed class ProductPage : HtmlPage;
}
