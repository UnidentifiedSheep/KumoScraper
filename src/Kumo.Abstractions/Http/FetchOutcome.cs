namespace Kumo.Abstractions.Http;

/// <summary>One attempt: a response or the error instead of it, and the verdict of the classifiers so far.</summary>
public sealed record FetchOutcome(Request Request, Response? Response, Exception? Error, ResponseVerdict Verdict);
