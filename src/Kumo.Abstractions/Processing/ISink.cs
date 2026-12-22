namespace Kumo.Abstractions.Processing;

/// <summary>Delivery is at-least-once, so writes should be idempotent.</summary>
public interface ISink<in T>
{
	ValueTask WriteAsync(T item, CancellationToken cancellationToken);
}
