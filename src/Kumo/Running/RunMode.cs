namespace Kumo.Running;

/// <param name="Offline">Reprocessing: no fetchers, navigators or StartFrom, and sites count as complete.</param>
/// <param name="ReleaseLeases">Leases of a dead process are taken back at once instead of waited out.</param>
/// <param name="Continued">A run that ran before: resumed or reprocessed.</param>
internal sealed record RunMode(bool Offline, bool ReleaseLeases, bool Continued = false)
{
	public static RunMode Online { get; } = new(false, false);

	public static RunMode Reprocessing { get; } = new(true, false, true);
}
