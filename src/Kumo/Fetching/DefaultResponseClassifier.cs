using Kumo.Abstractions.Http;

namespace Kumo.Fetching;

/// <summary>
/// Decides by status and error. Used alone when a site sets no classifiers; in a chain of your own put it
/// (or a class inheriting it) first. Inherit to change the table.
/// </summary>
public class DefaultResponseClassifier(TimeProvider time) : IResponseClassifier
{
	public ResponseVerdict Classify(FetchOutcome outcome)
	{
		ArgumentNullException.ThrowIfNull(outcome);

		if (outcome.Error is { } error)
			return OnException(error);

		var response = outcome.Response
			?? throw new ArgumentException("An outcome has either a response or an error.", nameof(outcome));

		return response.StatusCode is >= 200 and < 300 ? OnSuccess(response) : OnStatus(response);
	}

	protected virtual ResponseVerdict OnSuccess(Response response) => ResponseVerdict.Accept;

	/// <summary>429 — blocked; 408 and 5xx — retry; 404 and 410 — reject; anything else — fail.</summary>
	protected virtual ResponseVerdict OnStatus(Response response)
	{
		ArgumentNullException.ThrowIfNull(response);

		var reason = $"HTTP {response.StatusCode}";
		return response.StatusCode switch
		{
			429 => ResponseVerdict.Blocked(reason) with { RetryAfter = RetryAfter(response) },
			408 or >= 500 => ResponseVerdict.Retry(reason, RetryAfter(response)),
			404 or 410 => ResponseVerdict.Reject(reason),
			_ => ResponseVerdict.Fail(reason),
		};
	}

	/// <summary>Network errors and timeouts are worth another try; a body over the limit is not.</summary>
	protected virtual ResponseVerdict OnException(Exception exception)
	{
		ArgumentNullException.ThrowIfNull(exception);

		return exception is InvalidDataException
			? ResponseVerdict.Fail(exception.Message)
			: ResponseVerdict.Retry(ResponseClassifiers.Describe(exception));
	}

	protected TimeSpan? RetryAfter(Response response) => RetryAfterHeader.Parse(response, time.GetUtcNow());
}
