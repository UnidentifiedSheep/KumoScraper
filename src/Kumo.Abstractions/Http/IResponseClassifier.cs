namespace Kumo.Abstractions.Http;

/// <summary>One link of a site's classifier chain: sees the attempt and the verdict so far, returns it or its own.</summary>
public interface IResponseClassifier
{
	ResponseVerdict Classify(FetchOutcome outcome);
}
