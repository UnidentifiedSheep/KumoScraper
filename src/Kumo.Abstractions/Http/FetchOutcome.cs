namespace Kumo.Abstractions.Http;

public sealed record FetchOutcome(Request Request, Response? Response, Exception? Error, ResponseVerdict Verdict)
{
	/// <summary>This attempt's number, from 1; blocks do not count.</summary>
	public int Attempt { get; init; } = 1;
}
