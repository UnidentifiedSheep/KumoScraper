using System.Collections.Frozen;
using System.Reflection;

namespace Kumo.Abstractions.Serialization;

/// <summary>Fixed at startup; a name is <see cref="KumoTypeAttribute"/> or the full name.</summary>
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

	/// <summary>Null when no type is registered under the name.</summary>
	public Type? TryResolve(string name) => name is not null && _types.TryGetValue(name, out var type) ? type : null;

	public Type Resolve(string name)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(name);

		return _types.TryGetValue(name, out var type)
			? type
			: throw new JournalFormatException(
				$"Type '{name}' is not registered. If the class was renamed, put [KumoType(\"{name}\")] on it.");
	}
}
