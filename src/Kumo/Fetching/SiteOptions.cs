using System.Net;
using Kumo.Abstractions.Http;

namespace Kumo.Fetching;

public sealed class SiteOptions
{
	private readonly List<Type> _classifiers = [];

	public SiteOptions(string name)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(name);
		Name = name;
	}

	public string Name { get; }

	/// <summary>Sent with every request; a request's own headers win.</summary>
	public IDictionary<string, string> Headers { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

	public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

	/// <summary>Downloads running at the same time for the whole site.</summary>
	public int MaxConcurrency { get; set; } = 4;

	/// <summary>After this many attempts a request that keeps failing is marked failed. Blocks do not count.</summary>
	public int MaxAttempts { get; set; } = 5;

	/// <summary>A request blocked this many times is marked failed, so an endless block still ends.</summary>
	public int MaxBlocked { get; set; } = 50;

	public long MaxBodyBytes { get; set; } = 32 * 1024 * 1024;

	public bool Cookies { get; set; } = true;

	/// <summary>Kept for the life of the site, so cookies survive handler rotation.</summary>
	public CookieContainer CookieContainer { get; } = new();

	public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromSeconds(2);

	public TimeSpan RetryMaxDelay { get; set; } = TimeSpan.FromMinutes(10);

	/// <summary>How often to look again when everything left in the queue waits for a retry.</summary>
	public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

	public Type Fetcher { get; private set; } = typeof(HttpFetcher);

	/// <summary>One instance per type: sites with the same limiter type share it, and so share its limits.</summary>
	public Type Limiter { get; private set; } = typeof(DomainRateLimiter);

	/// <summary>Created for the site (see <see cref="SiteComponents"/>).</summary>
	public Type RetryStrategy { get; private set; } = typeof(ExponentialRetryStrategy);

	/// <summary>The site's chain, in order; empty means <see cref="DefaultResponseClassifier"/> alone.</summary>
	public IReadOnlyList<Type> Classifiers => _classifiers;

	/// <summary>Long enough to cover waiting for the limiter and the download itself.</summary>
	public TimeSpan LeaseFor => Timeout * 2 + TimeSpan.FromMinutes(1);

	/// <summary>Replaces <see cref="HttpFetcher"/>; there is one fetcher per site.</summary>
	public SiteOptions SetFetcher<TFetcher>() where TFetcher : class, IFetcher
	{
		Fetcher = typeof(TFetcher);
		return this;
	}

	/// <summary>Replaces <see cref="DomainRateLimiter"/>; there is one limiter per site.</summary>
	public SiteOptions SetLimiter<TLimiter>() where TLimiter : class, IRequestLimiter
	{
		Limiter = typeof(TLimiter);
		return this;
	}

	/// <summary>Replaces <see cref="ExponentialRetryStrategy"/>: when to retry and when to give up.</summary>
	public SiteOptions SetRetryStrategy<TStrategy>() where TStrategy : class, IRetryStrategy
	{
		RetryStrategy = typeof(TStrategy);
		return this;
	}

	/// <summary>
	/// Adds a link to the end of the chain. A chain of your own replaces the default classifier:
	/// put <see cref="DefaultResponseClassifier"/> (or a class inheriting it) first to keep its status table,
	/// otherwise every response starts as Accept whatever its status (errors start as Retry).
	/// </summary>
	public SiteOptions UseClassifier<TClassifier>() where TClassifier : class, IResponseClassifier
	{
		_classifiers.Add(typeof(TClassifier));
		return this;
	}
}
