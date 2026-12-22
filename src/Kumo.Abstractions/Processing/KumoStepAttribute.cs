namespace Kumo.Abstractions.Processing;

/// <summary>Pins a step's stored name (offsets, journal), so renaming the class does not break old runs.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class KumoStepAttribute(string name) : Attribute
{
	public string Name { get; } = name;
}
