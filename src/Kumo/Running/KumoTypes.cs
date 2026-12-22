using Kumo.Abstractions.Http;
using Kumo.Abstractions.Pages;
using Kumo.Abstractions.Serialization;
using Kumo.Pipelines;

namespace Kumo.Running;

internal static class KumoTypes
{
	/// <summary>Plus every concrete page type of their assemblies: pages only requested show up in no signature.</summary>
	public static TypeRegistry Create(IEnumerable<PipelineDefinition> pipelines, IEnumerable<Type>? registered = null)
	{
		var list = pipelines.ToList();
		var used = list.SelectMany(p => p.Sites.SelectMany(s => s.StartRequests.Select(r => r.PageType)))
			.Concat(list.SelectMany(p => p.Steps.SelectMany(s => s.Types)))
			.Concat(registered ?? [])
			.Where(t => t != typeof(Request))
			.ToList();

		var assemblies = list.SelectMany(p => p.Steps)
			.Select(s => s.ScanRoot)
			.OfType<Type>()
			.Concat(used)
			.Select(t => t.Assembly)
			.Distinct();

		var pages = assemblies
			.SelectMany(LoadableTypes)
			.Where(t => typeof(Page).IsAssignableFrom(t) && !t.IsAbstract && !t.ContainsGenericParameters
				&& t.GetConstructor(Type.EmptyTypes) is not null);

		return TypeRegistry.Create(used.Concat(pages));
	}

	// A type with a missing optional dependency must not stop the scan of the rest.
	private static IEnumerable<Type> LoadableTypes(System.Reflection.Assembly assembly)
	{
		try
		{
			return assembly.GetTypes();
		}
		catch (System.Reflection.ReflectionTypeLoadException e)
		{
			return e.Types.OfType<Type>();
		}
	}
}
