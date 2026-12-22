using System.Reflection;
using Kumo.Abstractions.Processing;

namespace Kumo.Pipelines;

internal static class StepNames
{
	/// <summary><see cref="KumoStepAttribute"/>, otherwise the type name, generics readable: <c>JsonLinesSink&lt;Product&gt;</c>.</summary>
	public static string Of(Type type) => type.GetCustomAttribute<KumoStepAttribute>()?.Name ?? Readable(type);

	private static string Readable(Type type)
	{
		if (!type.IsGenericType)
			return type.Name;

		var name = type.Name[..type.Name.IndexOf('`', StringComparison.Ordinal)];
		return $"{name}<{string.Join(", ", type.GetGenericArguments().Select(Readable))}>";
	}
}
