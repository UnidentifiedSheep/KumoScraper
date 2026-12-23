using System.Diagnostics.CodeAnalysis;
using Kumo.Abstractions.Http;

namespace Kumo.Abstractions.Pages;

/// <summary>Concrete page types need a public parameterless constructor.</summary>
public abstract class Page : IDisposable
{
	private const DynamicallyAccessedMemberTypes Ctor =
		DynamicallyAccessedMemberTypes.PublicParameterlessConstructor;

	private static readonly IReadOnlyDictionary<string, string> NoMeta = new Dictionary<string, string>();

	private Response? _response;
	private bool _ownsParent;

	public Response Response => _response ?? throw new InvalidOperationException(
		$"Page '{GetType().Name}' is not initialized. Create pages with Page.Create.");

	public Page? Parent { get; private set; }

	public Uri Url => Response.Url;

	public ReadOnlyMemory<byte> Body => Response.Body;

	/// <summary>What the request that brought this page carried (<c>Request.With</c>).</summary>
	public IReadOnlyDictionary<string, string> Meta => Response.Request.Meta ?? NoMeta;

	public TPage? ParentAs<TPage>() where TPage : Page => Parent as TPage;

	/// <param name="ownsParent">Dispose the parent together with this page.</param>
	public static TPage Create<TPage>(Response response, Page? parent = null, bool ownsParent = false)
		where TPage : Page, new()
	{
		var page = new TPage();
		page.Initialize(response, parent, ownsParent);
		return page;
	}

	public static Page Create(
		[DynamicallyAccessedMembers(Ctor)] Type pageType,
		Response response,
		Page? parent = null,
		bool ownsParent = false)
	{
		EnsurePageType(pageType);
		var page = (Page)Activator.CreateInstance(pageType)!;
		page.Initialize(response, parent, ownsParent);
		return page;
	}

	public static void EnsurePageType([DynamicallyAccessedMembers(Ctor)] Type pageType)
	{
		ArgumentNullException.ThrowIfNull(pageType);

		if (!typeof(Page).IsAssignableFrom(pageType))
			throw new ArgumentException($"'{pageType}' does not derive from {nameof(Page)}.", nameof(pageType));
		if (pageType.IsAbstract || pageType.ContainsGenericParameters)
			throw new ArgumentException($"Page type '{pageType}' must be a concrete type.", nameof(pageType));
		if (pageType.GetConstructor(Type.EmptyTypes) is null)
			throw new ArgumentException(
				$"Page type '{pageType}' must have a public parameterless constructor.",
				nameof(pageType));
	}

	public void Dispose()
	{
		Dispose(true);
		GC.SuppressFinalize(this);
	}

	protected virtual void Dispose(bool disposing)
	{
		if (disposing && _ownsParent)
			Parent?.Dispose();
	}

	private void Initialize(Response response, Page? parent, bool ownsParent)
	{
		ArgumentNullException.ThrowIfNull(response);

		if (_response is not null)
			throw new InvalidOperationException($"Page '{GetType().Name}' is already initialized.");

		_response = response;
		Parent = parent;
		_ownsParent = ownsParent && parent is not null;
	}
}
