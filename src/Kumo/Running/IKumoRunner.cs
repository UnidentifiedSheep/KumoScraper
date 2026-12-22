using Kumo.Abstractions.Storage;

namespace Kumo.Running;

public interface IKumoRunner
{
	/// <summary>Starts a new run and returns when everything is fetched and processed.</summary>
	Task<RunInfo> RunAsync(string pipeline, CancellationToken cancellationToken = default);
}
