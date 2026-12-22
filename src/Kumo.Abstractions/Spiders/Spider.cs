using Kumo.Abstractions.Http;

namespace Kumo.Abstractions.Spiders;

public abstract class Spider : SpiderBase
{
	public abstract IEnumerable<Request> Start();
}
