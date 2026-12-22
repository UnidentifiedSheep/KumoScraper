using Kumo.Abstractions.Failures;

namespace Kumo.Abstractions.Storage;

/// <param name="Action">Skip (the entry was passed over, the request failed) or Stop (the run stopped here).</param>
public sealed record NewFailure(FailureKind Kind, FailureAction Action, string Stage, string Error, long? Seq = null, long? RequestId = null);
