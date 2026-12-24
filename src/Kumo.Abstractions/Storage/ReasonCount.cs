namespace Kumo.Abstractions.Storage;

/// <param name="Status">Rejected or Failed; Pending for those waiting for a retry.</param>
/// <param name="Reason">The request's last error as stored.</param>
public sealed record ReasonCount(RequestStatus Status, string Reason, int Count);
