using System.Reflection;
using System.Runtime.ExceptionServices;
using Kumo.Abstractions.Http;
using Kumo.Abstractions.Pages;
using Kumo.Abstractions.Spiders;

namespace Kumo.Spiders;

/// <summary>Runs the handler named in the page's request.</summary>
internal sealed class SpiderDispatcher
{
	private readonly SpiderBase _spider;
	private readonly SpiderDescriptor _descriptor;

	public SpiderDispatcher(SpiderBase spider, SpiderDescriptor descriptor)
	{
		ArgumentNullException.ThrowIfNull(spider);
		ArgumentNullException.ThrowIfNull(descriptor);

		if (spider.GetType() != descriptor.SpiderType)
			throw new ArgumentException(
				$"Descriptor is for '{descriptor.SpiderType.Name}', spider is '{spider.GetType().Name}'.",
				nameof(descriptor));

		_spider = spider;
		_descriptor = descriptor;
	}

	public IAsyncEnumerable<Request> Dispatch(Page page)
	{
		ArgumentNullException.ThrowIfNull(page);

		var name = page.Response.Request.Handler
			?? throw new InvalidOperationException($"'{page.GetType().Name}' is a leaf page and has no handler.");

		return Dispatch(page, name);
	}

	public IAsyncEnumerable<Request> Dispatch(Page page, string name)
	{
		ArgumentNullException.ThrowIfNull(page);
		ArgumentException.ThrowIfNullOrWhiteSpace(name);

		if (!_descriptor.Handlers.TryGetValue(name, out var handler))
			throw new InvalidOperationException($"Spider '{_descriptor.SpiderType.Name}' has no handler '{name}'.");
		if (!handler.PageType.IsInstanceOfType(page))
			throw new InvalidOperationException(
				$"Handler '{name}' expects '{handler.PageType.Name}', got '{page.GetType().Name}'.");

		object? result;
		try
		{
			result = handler.Method.Invoke(handler.Method.IsStatic ? null : _spider, [page]);
		}
		catch (TargetInvocationException e) when (e.InnerException is not null)
		{
			ExceptionDispatchInfo.Throw(e.InnerException);
			throw;
		}

		return handler.IsAsync
			? (IAsyncEnumerable<Request>)result!
			: ((IEnumerable<Request>)result!).ToAsyncEnumerable();
	}
}
