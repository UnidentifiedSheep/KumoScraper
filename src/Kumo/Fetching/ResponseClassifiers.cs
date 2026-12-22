using Kumo.Abstractions.Http;
namespace Kumo.Fetching;

public static class ResponseClassifiers
{
	public static IReadOnlyList<IResponseClassifier> Create(IServiceProvider services, SiteOptions site)
	{
		ArgumentNullException.ThrowIfNull(services);
		ArgumentNullException.ThrowIfNull(site);

		IEnumerable<Type> types = site.Classifiers.Count > 0 ? site.Classifiers : [typeof(DefaultResponseClassifier)];
		return [.. types.Select(type => SiteComponents.Create<IResponseClassifier>(services, site, type))];
	}

	/// <summary>Starts from Accept for a response, Retry for an error; a throwing classifier fails the request.</summary>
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

		// Nothing to store without a response; accepting it would bring the request back forever.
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
