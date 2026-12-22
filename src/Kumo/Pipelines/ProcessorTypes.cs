using Kumo.Abstractions.Pages;
using Kumo.Abstractions.Processing;

namespace Kumo.Pipelines;

internal static class ProcessorTypes
{
	/// <summary>The page type <paramref name="processor"/> reads to produce <paramref name="output"/>, if any.</summary>
	public static Type? PageInput(Type processor, Type output)
	{
		var pages = processor.GetInterfaces()
			.Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IProcessor<,>))
			.Select(i => i.GetGenericArguments())
			.Where(a => a[1] == output && typeof(Page).IsAssignableFrom(a[0]) && !a[0].IsAbstract)
			.Select(a => a[0])
			.ToList();

		return pages.Count switch
		{
			1 => pages[0],
			0 => null,
			_ => throw new ArgumentException(
				$"'{processor.Name}' reads several page types to produce {output.Name}; split it into one processor per page."),
		};
	}
}
