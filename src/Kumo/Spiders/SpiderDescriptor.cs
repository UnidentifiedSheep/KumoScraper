using System.Collections.Frozen;
using System.Reflection;
using Kumo.Abstractions.Http;
using Kumo.Abstractions.Pages;
using Kumo.Abstractions.Spiders;

namespace Kumo.Spiders;

/// <summary>Handlers of a spider type, found and validated once.</summary>
internal sealed class SpiderDescriptor
{
	private const BindingFlags DeclaredMethods =
		BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic |
		BindingFlags.DeclaredOnly;

	private SpiderDescriptor(Type spiderType, FrozenDictionary<string, SpiderHandler> handlers)
	{
		SpiderType = spiderType;
		Handlers = handlers;
	}

	public Type SpiderType { get; }

	public FrozenDictionary<string, SpiderHandler> Handlers { get; }

	public static SpiderDescriptor Describe(Type spiderType)
	{
		ArgumentNullException.ThrowIfNull(spiderType);

		if (!typeof(SpiderBase).IsAssignableFrom(spiderType) || spiderType.IsAbstract)
			throw new ArgumentException($"'{spiderType}' is not a concrete spider.", nameof(spiderType));

		var handlers = new Dictionary<string, SpiderHandler>();
		var errors = new List<string>();

		foreach (var method in FindHandlerMethods(spiderType))
		{
			var pageType = method.GetParameters()[0].ParameterType;

			if (method.IsGenericMethodDefinition)
				errors.Add($"'{method.Name}' must not be generic.");
			else if (pageType.IsAbstract || pageType.GetConstructor(Type.EmptyTypes) is null)
				errors.Add($"'{method.Name}': page '{pageType.Name}' must be concrete with a parameterless constructor.");
			else if (!handlers.TryAdd(method.Name, Create(method, pageType)))
				errors.Add($"'{method.Name}' is overloaded; handlers are resolved by name.");
		}

		if (errors.Count > 0)
			throw new InvalidOperationException(
				$"Spider '{spiderType.Name}' has invalid handlers:{Environment.NewLine}" +
				string.Join(Environment.NewLine, errors.Select(e => $" - {e}")));

		return new SpiderDescriptor(spiderType, handlers.ToFrozenDictionary());
	}

	private static IEnumerable<MethodInfo> FindHandlerMethods(Type spiderType)
	{
		var seen = new HashSet<MethodInfo>();

		for (var type = spiderType; type != typeof(SpiderBase); type = type.BaseType!)
		{
			foreach (var method in type.GetMethods(DeclaredMethods))
			{
				if (IsHandler(method) && seen.Add(method.GetBaseDefinition()))
					yield return method;
			}
		}
	}

	private static bool IsHandler(MethodInfo method)
	{
		var parameters = method.GetParameters();

		return parameters.Length == 1
			&& typeof(Page).IsAssignableFrom(parameters[0].ParameterType)
			&& (method.ReturnType == typeof(IAsyncEnumerable<Request>) ||
				method.ReturnType == typeof(IEnumerable<Request>));
	}

	private static SpiderHandler Create(MethodInfo method, Type pageType)
		=> new(method.Name, pageType, method, method.ReturnType == typeof(IAsyncEnumerable<Request>));
}
