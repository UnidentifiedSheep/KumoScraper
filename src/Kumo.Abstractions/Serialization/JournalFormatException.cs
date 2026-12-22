namespace Kumo.Abstractions.Serialization;

/// <summary>A stored record no longer matches its type; retrying cannot help, the code has to.</summary>
public sealed class JournalFormatException : InvalidOperationException
{
	public JournalFormatException(string message, Exception? inner = null)
		: base(message, inner)
	{
	}
}
