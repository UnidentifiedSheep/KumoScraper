using Microsoft.Extensions.DependencyInjection;

namespace Kumo.Fetching;

public static class SiteComponents
{
	/// <summary>
	/// A site's fetcher, limiter, strategy or classifier from the container; the site's <see cref="SiteOptions"/>
	/// is passed when a constructor takes it.
	/// </summary>
	public static T Create<T>(IServiceProvider services, SiteOptions site, Type type)
	{
		ArgumentNullException.ThrowIfNull(services);
		ArgumentNullException.ThrowIfNull(site);
		ArgumentNullException.ThrowIfNull(type);

		if (!typeof(T).IsAssignableFrom(type))
			throw new ArgumentException($"'{type}' is not a {typeof(T).Name}.", nameof(type));

		var takesSite = type.GetConstructors().Any(c => c.GetParameters().Any(p => p.ParameterType == typeof(SiteOptions)));
		return (T)(takesSite
			? ActivatorUtilities.CreateInstance(services, type, site)
			: ActivatorUtilities.CreateInstance(services, type));
	}
}
