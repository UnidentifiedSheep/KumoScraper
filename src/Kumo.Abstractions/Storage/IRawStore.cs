namespace Kumo.Abstractions.Storage;

public interface IRawStore
{
	Task<string> PutAsync(Guid runId, ReadOnlyMemory<byte> body, CancellationToken cancellationToken);

	/// <exception cref="KeyNotFoundException">No body with this key.</exception>
	Task<ReadOnlyMemory<byte>> GetAsync(string key, CancellationToken cancellationToken);

	Task DeleteRunAsync(Guid runId, CancellationToken cancellationToken);
}
