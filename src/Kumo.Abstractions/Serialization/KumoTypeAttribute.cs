namespace Kumo.Abstractions.Serialization;

/// <summary>Pins the name stored in journals, so renaming the class does not break old runs.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false)]
public sealed class KumoTypeAttribute(string name) : Attribute
{
	public string Name { get; } = name;
}
