using Kumo.Abstractions.Http;
namespace Kumo.Fetching;

public static class ResponseClassifiers
{
	/// <summary>The site's chain from the container; <see cref="DefaultResponseClassifier"/> when the site set none.</summary>
	public static IReadOnlyList<IResponseClassifier> Create(IServiceProvider services, SiteOptions site)
	{
		ArgumentNullException.ThrowIfNull(services);
		ArgumentNullException.ThrowIfNull(site);

		IEnumerable<Type> types = site.Classifiers.Count > 0 ? site.Classifiers : [typeof(DefaultResponseClassifier)];
		return [.. types.Select(type => SiteComponents.Create<IResponseClassifier>(services, site, type))];
	}

	/// <summary>
	/// Each classifier sees the verdict so far and returns it or its own. The chain starts from Accept for a response
	/// and from Retry for an error, so a chain without the default classifier still retries network errors.
	/// A classifier that throws fails the request with its error instead of leaving it to come back forever.
	/// </summary>
	public static ResponseVerdict Run(IReadOnlyList<IResponseClassifier> chain, Request request, Response? response, Exception? error)
	{
		ArgumentNullException.ThrowIfNull(chain);

		var start = error is null ? ResponseVerdict.Accept : ResponseVerdict.Retry(Describe(error));
		var outcome = new FetchOutcome(request, response, error, start);
		foreach (var classifier in chain)
		{
			try
			{
				outcome = outcome with { Verdict = classifier.Classify(outcome) };
			}
			catch (Exception e)
			{
				return ResponseVerdict.Fail($"Classifier {classifier.GetType().Name} failed: {Describe(e)}");
			}
		}

		// There is nothing to store without a response; accepting it would bring the request back forever.
		return outcome.Verdict.Kind == ResponseVerdictKind.Accept && response is null
			? ResponseVerdict.Fail($"Accepted without a response: {(error is null ? "no error either" : Describe(error))}")
			: outcome.Verdict;
	}

	public static string Describe(Exception error)
	{
		ArgumentNullException.ThrowIfNull(error);
		return $"{error.GetType().Name}: {error.Message}";
	}
}
