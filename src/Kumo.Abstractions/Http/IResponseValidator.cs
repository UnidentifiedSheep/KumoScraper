namespace Kumo.Abstractions.Http;

/// <summary>Checks a response before it becomes a page: catches captchas, soft 404s, maintenance pages served with 200.</summary>
public interface IResponseValidator
{
	ResponseVerdict Validate(Response response);
}
