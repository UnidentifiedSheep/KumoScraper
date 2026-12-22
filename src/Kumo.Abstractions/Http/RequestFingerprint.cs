using System.Security.Cryptography;
using System.Text;

namespace Kumo.Abstractions.Http;

/// <summary>Identity of a request for deduplication: method, normalized URL, page type and body.</summary>
public static class RequestFingerprint
{
	public static string Compute(Request request)
	{
		ArgumentNullException.ThrowIfNull(request);

		if (!request.Url.IsAbsoluteUri)
			throw new ArgumentException(
				$"'{request.Url}' is relative; resolve it against the parent page first.",
				nameof(request));

		using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
		hash.AppendData(Encoding.UTF8.GetBytes(
			$"{request.Method.ToUpperInvariant()}\n{NormalizeUrl(request.Url)}\n{request.PageType.FullName}\n"));
		hash.AppendData(request.Body.Span);

		return Convert.ToHexStringLower(hash.GetHashAndReset().AsSpan(0, 16));
	}

	/// <summary>Lower-case scheme and host, no default port or fragment, query parameters sorted.</summary>
	public static string NormalizeUrl(Uri url)
	{
		ArgumentNullException.ThrowIfNull(url);

		var builder = new StringBuilder()
			.Append(url.Scheme)
			.Append("://")
			.Append(url.IdnHost);

		if (!url.IsDefaultPort)
			builder.Append(':').Append(url.Port);

		builder.Append(url.AbsolutePath);

		var query = url.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries);
		if (query.Length > 0)
		{
			Array.Sort(query, StringComparer.Ordinal);
			builder.Append('?').AppendJoin('&', query);
		}

		return builder.ToString();
	}
}
