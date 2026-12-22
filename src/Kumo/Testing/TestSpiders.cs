using Kumo.Abstractions.Http;
using Kumo.Abstractions.Pages;
using Kumo.Abstractions.Spiders;
using Kumo.Spiders;

namespace Kumo.Testing;

public static class TestSpiders
{
	extension(SpiderBase spider)
	{
		/// <summary>Runs a handler (private ones too) the way the engine does, validating the spider first.</summary>
		public async Task<IReadOnlyList<Request>> NavigateAsync(
			Page page,
			string handler,
			CancellationToken cancellationToken = default)
		{
			ArgumentNullException.ThrowIfNull(spider);

			var dispatcher = new SpiderDispatcher(spider, SpiderDescriptor.Describe(spider.GetType()));
			return await dispatcher.Dispatch(page, handler).ToListAsync(cancellationToken).ConfigureAwait(false);
		}
	}
}
