using Kumo.Abstractions.Http;
using Kumo.Fetching;
using Microsoft.Extensions.DependencyInjection;

namespace Kumo.Tests.Fetching;

public sealed class SiteOptionsTests
{
	[Fact]
	public void Defaults()
	{
		var site = new SiteOptions("shop");

		Assert.Equal(typeof(HttpFetcher), site.Fetcher);
		Assert.Equal(typeof(DomainRateLimiter), site.Limiter);
		Assert.Equal(typeof(ExponentialRetryStrategy), site.RetryStrategy);
		Assert.Empty(site.Classifiers);
	}

	[Fact]
	public void Set_replaces_and_use_appends()
	{
		var site = new SiteOptions("shop")
			.SetFetcher<OtherFetcher>()
			.SetLimiter<OtherLimiter>()
			.SetLimiter<DomainRateLimiter>()
			.UseClassifier<DefaultResponseClassifier>()
			.UseClassifier<DefaultResponseClassifier>();

		Assert.Equal(typeof(OtherFetcher), site.Fetcher);
		Assert.Equal(typeof(DomainRateLimiter), site.Limiter);
		Assert.Equal(2, site.Classifiers.Count);
	}

	[Fact]
	public void Components_get_the_site_options_when_they_ask_for_them()
	{
		using var services = new ServiceCollection().BuildServiceProvider();
		var site = new SiteOptions("shop");

		Assert.Same(site, Assert.IsType<TakesSite>(SiteComponents.Create<IRetryStrategy>(services, site, typeof(TakesSite))).Site);
		Assert.IsType<IgnoresSite>(SiteComponents.Create<IRetryStrategy>(services, site, typeof(IgnoresSite)));
		Assert.Throws<ArgumentException>(() => { SiteComponents.Create<IRetryStrategy>(services, site, typeof(OtherFetcher)); });
	}

	private sealed class TakesSite(SiteOptions site) : IRetryStrategy
	{
		public SiteOptions Site { get; } = site;

		public DateTimeOffset? NextAttempt(Kumo.Abstractions.Storage.QueuedRequest request, ResponseVerdict verdict, DateTimeOffset now) => null;
	}

	private sealed class IgnoresSite : IRetryStrategy
	{
		public DateTimeOffset? NextAttempt(Kumo.Abstractions.Storage.QueuedRequest request, ResponseVerdict verdict, DateTimeOffset now) => null;
	}

	private sealed class OtherFetcher : IFetcher
	{
		public Task<Response> FetchAsync(Request request, FetchContext context, CancellationToken cancellationToken) => throw new NotSupportedException();
	}

	private sealed class OtherLimiter : IRequestLimiter
	{
		public ValueTask<IDisposable> AcquireAsync(Request request, FetchContext context, CancellationToken cancellationToken) => throw new NotSupportedException();

		public void Report(Request request, FetchContext context, ResponseVerdict verdict) => throw new NotSupportedException();
	}
}
