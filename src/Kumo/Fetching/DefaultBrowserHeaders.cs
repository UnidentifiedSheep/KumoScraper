using System.Collections.Frozen;

namespace Kumo.Fetching;

/// <summary>What a desktop browser sends, so a site that turns away bare clients answers; updated with releases.</summary>
internal static class DefaultBrowserHeaders
{
	public static FrozenDictionary<string, string> All { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
	{
		["User-Agent"] = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/143.0.0.0 Safari/537.36",
		["Accept"] = "text/html,application/xhtml+xml,application/xml;q=0.9,image/avif,image/webp,image/apng,*/*;q=0.8",
		["Accept-Language"] = "en-US,en;q=0.9",
	}.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
}
