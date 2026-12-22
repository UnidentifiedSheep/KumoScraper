using Kumo.Abstractions.Failures;

namespace Kumo.Abstractions.Storage;

public sealed record NewFailure(FailureKind Kind, string Stage, string Error, long? Seq = null, long? RequestId = null);
