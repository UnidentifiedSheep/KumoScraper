using System.Diagnostics.CodeAnalysis;
using Kumo.Abstractions.Http;

namespace Kumo.Abstractions.Pages;

/// <summary>A downloaded page. Concrete page types need a public parameterless constructor.</summary>
public abstract class Page : IDisposable
{
	private const DynamicallyAccessedMemberTypes Ctor =
		DynamicallyAccessedMemberTypes.PublicParameterlessConstructor;

	private Response? _response;

	public Response Response => _response ?? throw new InvalidOperationException(
		$"Page '{GetType().Name}' is not initialized. Create pages with Page.Create.");

	/// <summary>The page this one was followed from.</summary>
	public Page? Parent { get; private set; }

	public Uri Url => Response.Url;

	public ReadOnlyMemory<byte> Body => Response.Body;

	public TPage? ParentAs<TPage>() where TPage : Page => Parent as TPage;

	public static TPage Create<TPage>(Response response, Page? parent = null)
		where TPage : Page, new()
	{
		var page = new TPage();
		page.Initialize(response, parent);
		return page;
	}

	public static Page Create(
		[DynamicallyAccessedMembers(Ctor)] Type pageType,
		Response response,
		Page? parent = null)
	{
		EnsurePageType(pageType);
		var page = (Page)Activator.CreateInstance(pageType)!;
		page.Initialize(response, parent);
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
	}

	private void Initialize(Response response, Page? parent)
	{
		ArgumentNullException.ThrowIfNull(response);

		if (_response is not null)
			throw new InvalidOperationException($"Page '{GetType().Name}' is already initialized.");

		_response = response;
		Parent = parent;
	}
}
