using Kumo.Abstractions.Failures;

namespace Kumo.Abstractions.Storage;

public sealed record FailureCount(string Stage, FailureKind Kind, int Count);
