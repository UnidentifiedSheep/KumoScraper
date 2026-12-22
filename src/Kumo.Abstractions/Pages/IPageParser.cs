using Kumo.Abstractions.Http;

namespace Kumo.Abstractions.Pages;

public interface IPageParser<out TDocument>
{
	TDocument Parse(Response response);
}
