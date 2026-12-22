using Kumo.Abstractions.Http;

namespace Kumo.Abstractions.Pages;

/// <summary>A page with a document, parsed lazily and once.</summary>
public abstract class Page<TDocument> : Page
{
	private readonly Lock _lock = new();
	private TDocument? _document;
	private bool _isParsed;
	private bool _isDisposed;

	/// <summary>Override on a concrete page to handle a site's quirks.</summary>
	protected abstract IPageParser<TDocument> Parser { get; }

	public TDocument Document
	{
		get
		{
			lock (_lock)
			{
				ObjectDisposedException.ThrowIf(_isDisposed, this);

				if (!_isParsed)
				{
					_document = Parser.Parse(Response);
					_isParsed = true;
				}

				return _document!;
			}
		}
	}

	public bool IsParsed
	{
		get
		{
			lock (_lock)
				return _isParsed;
		}
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing)
		{
			lock (_lock)
			{
				if (!_isDisposed && _isParsed && _document is IDisposable disposable)
					disposable.Dispose();

				_isDisposed = true;
				_document = default;
			}
		}

		base.Dispose(disposing);
	}
}
