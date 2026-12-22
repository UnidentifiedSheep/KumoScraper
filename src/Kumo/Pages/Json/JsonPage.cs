using System.Text.Json;
using Kumo.Abstractions.Pages;

namespace Kumo.Pages.Json;

public abstract class JsonPage : Page<JsonDocument>
{
	protected override IPageParser<JsonDocument> Parser => JsonPageParser.Default;
}
