using System.Text;

namespace Kumo.Sinks;

internal static class TextFiles
{
	/// <summary>Without a byte order mark: JSON Lines and CSV readers choke on it.</summary>
	public static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
}
