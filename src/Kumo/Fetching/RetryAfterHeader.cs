using System.Globalization;
using Kumo.Abstractions.Http;

namespace Kumo.Fetching;

public static class RetryAfterHeader
{
	/// <summary><c>Retry-After</c> as seconds or as an HTTP date; <c>null</c> when absent or in the past.</summary>
	public static TimeSpan? Parse(Response response, DateTimeOffset now)
	{
		ArgumentNullException.ThrowIfNull(response);

		if (response.Headers.GetValueOrDefault("Retry-After") is not { } value)
			return null;

		if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
			return TimeSpan.FromSeconds(seconds);

		return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) && at > now
			? at - now
			: null;
	}
}
