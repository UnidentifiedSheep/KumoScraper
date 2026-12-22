namespace Kumo.Abstractions.Http;

/// <summary>A link of the site's chain: sees the verdict so far, returns it or its own.</summary>
public interface IResponseClassifier
{
	ResponseVerdict Classify(FetchOutcome outcome);
}
