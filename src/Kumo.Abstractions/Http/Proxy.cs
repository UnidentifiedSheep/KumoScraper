namespace Kumo.Abstractions.Http;

/// <param name="Address">http, https, socks4, socks4a or socks5.</param>
public sealed record Proxy(Uri Address, string? User = null, string? Password = null)
{
	/// <summary>Without the password, so logs do not leak it.</summary>
	public override string ToString() => User is null ? Address.ToString() : $"{User}@{Address}";
}
