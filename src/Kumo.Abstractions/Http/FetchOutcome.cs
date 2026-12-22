namespace Kumo.Abstractions.Http;

public sealed record FetchOutcome(Request Request, Response? Response, Exception? Error, ResponseVerdict Verdict);
