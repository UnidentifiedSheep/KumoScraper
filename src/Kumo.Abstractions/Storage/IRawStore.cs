namespace Kumo.Abstractions.Storage;

/// <summary>Response bodies, kept per run so a run is deleted as a whole.</summary>
public interface IRawStore
{
	/// <param name="runId">An existing run.</param>
	/// <returns>Key to read the body back.</returns>
	Task<string> PutAsync(Guid runId, ReadOnlyMemory<byte> body, CancellationToken cancellationToken);

	/// <exception cref="KeyNotFoundException">No body with this key.</exception>
	Task<ReadOnlyMemory<byte>> GetAsync(string key, CancellationToken cancellationToken);

	Task DeleteRunAsync(Guid runId, CancellationToken cancellationToken);
}
