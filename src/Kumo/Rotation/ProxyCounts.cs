namespace Kumo.Rotation;

/// <param name="Resting">Alive, but out for a while after a block or a missed answer.</param>
/// <param name="Checking">Under a check that brings it in or keeps it out.</param>
public sealed record ProxyCounts(int Alive, int Resting, int Dead, int Checking);
