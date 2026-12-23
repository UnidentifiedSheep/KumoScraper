using Microsoft.Extensions.DependencyInjection;

namespace Kumo.Fetching;

public static class SiteComponents
{
	/// <summary>From the container; <see cref="SiteOptions"/> is passed when a constructor takes it.</summary>
	public static T Create<T>(IServiceProvider services, SiteOptions site, Type type) => Create<T>(services, site, type, []);

	internal static T Create<T>(IServiceProvider services, SiteOptions site, Type type, params object[] extra)
	{
		ArgumentNullException.ThrowIfNull(services);
		ArgumentNullException.ThrowIfNull(site);
		ArgumentNullException.ThrowIfNull(type);

		if (!typeof(T).IsAssignableFrom(type))
			throw new ArgumentException($"'{type}' is not a {typeof(T).Name}.", nameof(type));

		object[] arguments = [.. extra.Prepend(site).Where(a => Takes(type, a.GetType()))];
		return (T)ActivatorUtilities.CreateInstance(services, type, arguments);
	}

	internal static bool Takes(Type type, Type argument)
		=> type.GetConstructors().Any(c => c.GetParameters().Any(p => p.ParameterType != typeof(object) && p.ParameterType.IsAssignableFrom(argument)));
}
