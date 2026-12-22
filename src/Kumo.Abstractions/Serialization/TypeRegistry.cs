using System.Collections.Frozen;
using System.Reflection;

namespace Kumo.Abstractions.Serialization;

/// <summary>
/// Names stored in journals and queues for the types of a pipeline, fixed at startup.
/// Name: <see cref="KumoTypeAttribute"/> or the full name.
/// </summary>
public sealed class TypeRegistry
{
	private readonly FrozenDictionary<string, Type> _types;
	private readonly FrozenDictionary<Type, string> _names;

	private TypeRegistry(FrozenDictionary<string, Type> types, FrozenDictionary<Type, string> names)
	{
		_types = types;
		_names = names;
	}

	public IReadOnlyCollection<Type> Types => _names.Keys;

	/// <exception cref="ArgumentException">Two types share a name, or a type has none.</exception>
	public static TypeRegistry Create(IEnumerable<Type> types)
	{
		ArgumentNullException.ThrowIfNull(types);

		var byName = new Dictionary<string, Type>(StringComparer.Ordinal);
		var byType = new Dictionary<Type, string>();

		foreach (var type in types.Distinct())
		{
			var name = type.GetCustomAttribute<KumoTypeAttribute>()?.Name
				?? type.FullName
				?? throw new ArgumentException($"Type '{type}' has no name to store.", nameof(types));

			if (byName.TryGetValue(name, out var other))
				throw new ArgumentException(
					$"Type name '{name}' is used by both '{other}' and '{type}'; set [KumoType] on one of them.",
					nameof(types));

			byName.Add(name, type);
			byType.Add(type, name);
		}

		return new TypeRegistry(byName.ToFrozenDictionary(StringComparer.Ordinal), byType.ToFrozenDictionary());
	}

	public string NameOf(Type type)
	{
		ArgumentNullException.ThrowIfNull(type);

		return _names.TryGetValue(type, out var name)
			? name
			: throw new InvalidOperationException(
				$"Type '{type}' is not registered. Use it in the pipeline or register it explicitly.");
	}

	public Type Resolve(string name)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(name);

		return _types.TryGetValue(name, out var type)
			? type
			: throw new InvalidOperationException(
				$"Type '{name}' is not registered. If the class was renamed, put [KumoType(\"{name}\")] on it.");
	}
}
