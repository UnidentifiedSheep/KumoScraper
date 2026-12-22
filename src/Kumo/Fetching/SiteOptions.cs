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

	/// <summary>A request's own headers win.</summary>
	public IDictionary<string, string> Headers { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

	public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

	public int MaxConcurrency { get; set; } = 4;

	/// <summary>Blocks do not count.</summary>
	public int MaxAttempts { get; set; } = 5;

	public int MaxBlocked { get; set; } = 50;

	public long MaxBodyBytes { get; set; } = 32 * 1024 * 1024;

	public bool Cookies { get; set; } = true;

	/// <summary>Outlives handler rotation, so cookies are kept.</summary>
	public CookieContainer CookieContainer { get; } = new();

	public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromSeconds(2);

	public TimeSpan RetryMaxDelay { get; set; } = TimeSpan.FromMinutes(10);

	public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

	public Type Fetcher { get; private set; } = typeof(HttpFetcher);

	/// <summary>One instance per type: sites with the same limiter share its limits.</summary>
	public Type Limiter { get; private set; } = typeof(DomainRateLimiter);

	public Type RetryStrategy { get; private set; } = typeof(ExponentialRetryStrategy);

	/// <summary>Empty means <see cref="DefaultResponseClassifier"/> alone.</summary>
	public IReadOnlyList<Type> Classifiers => _classifiers;

	public TimeSpan LeaseFor => Timeout * 2 + TimeSpan.FromMinutes(1);

	public SiteOptions SetFetcher<TFetcher>() where TFetcher : class, IFetcher
	{
		Fetcher = typeof(TFetcher);
		return this;
	}

	public SiteOptions SetLimiter<TLimiter>() where TLimiter : class, IRequestLimiter
	{
		Limiter = typeof(TLimiter);
		return this;
	}

	public SiteOptions SetRetryStrategy<TStrategy>() where TStrategy : class, IRetryStrategy
	{
		RetryStrategy = typeof(TStrategy);
		return this;
	}

	/// <summary>A chain of your own replaces the default: put <see cref="DefaultResponseClassifier"/> first to keep its table.</summary>
	public SiteOptions UseClassifier<TClassifier>() where TClassifier : class, IResponseClassifier
	{
		_classifiers.Add(typeof(TClassifier));
		return this;
	}
}
