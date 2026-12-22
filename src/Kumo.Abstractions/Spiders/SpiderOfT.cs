using Kumo.Abstractions.Http;

namespace Kumo.Abstractions.Spiders;

/// <summary>Starts from items of a previous stage.</summary>
public abstract class Spider<TInput> : SpiderBase
{
	public abstract IEnumerable<Request> Start(TInput input);
}
