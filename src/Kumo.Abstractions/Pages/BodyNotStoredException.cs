namespace Kumo.Abstractions.Pages;

/// <summary>The page went straight to a direct sink, so its body was never stored and no retry brings it back.</summary>
public sealed class BodyNotStoredException : InvalidOperationException
{
	public BodyNotStoredException(string pageType, long seq)
		: base($"Page {seq} of type {pageType} went straight to a direct sink, so its body was not stored.")
	{
		PageType = pageType;
		Seq = seq;
	}

	public string PageType { get; }

	public long Seq { get; }
}
