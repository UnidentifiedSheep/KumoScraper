using Kumo.Abstractions.Http;
using Kumo.Abstractions.Pages;

namespace Kumo.Abstractions.Spiders;

/// <summary>
/// Handlers are methods of the spider taking one page and returning
/// <c>IAsyncEnumerable&lt;Request&gt;</c> or <c>IEnumerable&lt;Request&gt;</c>.
/// </summary>
public abstract class SpiderBase
{
	/// <summary>Detects blocks that look like success, e.g. a captcha with 200 OK.</summary>
	public virtual bool IsBlocked(Response response) => false;

	protected Request Get(string url, Delegate handler) => Get(ToUri(url), handler);

	protected Request Get(Uri url, Delegate handler)
	{
		ArgumentNullException.ThrowIfNull(handler);

		var method = handler.Method;
		if (method.Name.Contains('<', StringComparison.Ordinal) ||
			method.DeclaringType?.IsAssignableFrom(GetType()) != true)
			throw new ArgumentException(
				"Handler must be a method of this spider, not a lambda or a local function.",
				nameof(handler));

		var parameters = method.GetParameters();
		if (parameters.Length != 1 || !typeof(Page).IsAssignableFrom(parameters[0].ParameterType))
			throw new ArgumentException($"Handler '{method.Name}' must take one page parameter.", nameof(handler));
		if (method.ReturnType != typeof(IAsyncEnumerable<Request>) && method.ReturnType != typeof(IEnumerable<Request>))
			throw new ArgumentException(
				$"Handler '{method.Name}' must return IAsyncEnumerable<Request> or IEnumerable<Request>.",
				nameof(handler));

		return new Request { Url = url, PageType = parameters[0].ParameterType, Handler = method.Name };
	}

	/// <summary>Leaf page: downloaded and stored for processors.</summary>
	protected static Request Get<TPage>(string url) where TPage : Page, new() => Get<TPage>(ToUri(url));

	protected static Request Get<TPage>(Uri url) where TPage : Page, new()
		=> new() { Url = url, PageType = typeof(TPage) };

	protected Request Follow(string url, Delegate handler) => Get(url, handler);

	protected Request Follow(Uri url, Delegate handler) => Get(url, handler);

	protected static Request Follow<TPage>(string url) where TPage : Page, new() => Get<TPage>(url);

	protected static Request Follow<TPage>(Uri url) where TPage : Page, new() => Get<TPage>(url);

	private static Uri ToUri(string url)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(url);
		return new Uri(url, UriKind.RelativeOrAbsolute);
	}
}
