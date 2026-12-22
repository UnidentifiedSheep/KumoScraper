namespace Kumo.Abstractions.Failures;

/// <summary>Decides what a failure means; a handler that throws stops the run.</summary>
public interface IKumoExceptionHandler
{
	ValueTask<FailureDecision> HandleAsync(KumoFailure failure, CancellationToken cancellationToken);
}
