using Kumo.Abstractions.Http;
using Kumo.Abstractions.Pages;
using Kumo.Abstractions.Storage;

namespace Kumo.Running;

/// <summary>For one launch of a run, not kept with it: limits on top of the sites' own, and what a new run starts from.</summary>
public class RunOptions
{
	private readonly Dictionary<Type, int> _limits = [];
	private readonly List<(string Site, Request Request)> _start = [];

	/// <summary>Per site at most this many requests in the run, e.g. for a trial run; with the site's own the smaller wins.</summary>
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

	/// <summary>Per page type, on every site that fetches it; see <c>SiteOptions.MaxRequestsOf</c>.</summary>
	public IReadOnlyDictionary<Type, int> Limits => _limits;

	internal IReadOnlyList<(string Site, Request Request)> Start => _start;

	public RunOptions Limit<TPage>(int max) where TPage : Page => Limit(typeof(TPage), max);

	public RunOptions Limit(Type pageType, int max)
	{
		Page.EnsurePageType(pageType);
		ArgumentOutOfRangeException.ThrowIfLessThan(max, 1);
		_limits[pageType] = max;
		return this;
	}

	/// <summary>A new run starts from these instead of the sites' start requests, a resumed one takes them in besides; parents of earlier runs stay behind.</summary>
	public RunOptions StartWith(string site, IEnumerable<Request> requests)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(site);
		ArgumentNullException.ThrowIfNull(requests);

		foreach (var request in requests)
		{
			if (!request.Url.IsAbsoluteUri)
				throw new ArgumentException($"Start URL '{request.Url}' must be absolute.", nameof(requests));

			_start.Add((site, request));
		}

		return this;
	}

	/// <summary>Requests of an earlier run, e.g. its rejected ones, each to its own site.</summary>
	public RunOptions StartWith(IEnumerable<QueuedRequest> requests)
	{
		ArgumentNullException.ThrowIfNull(requests);

		foreach (var request in requests)
			StartWith(request.Site, [request.Request]);

		return this;
	}
}
