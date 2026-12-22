using System.Collections.Concurrent;
using System.Net;
using Kumo.Abstractions.Http;

namespace Kumo.Fetching;

/// <summary>
/// The handler's proxy: the one chosen for the current attempt, else the system default. A handler serves many
/// attempts, so the choice travels with the attempt; credentials are kept by address, as connections open apart from it.
/// </summary>
internal sealed class ContextProxy : IWebProxy
{
	private static readonly AsyncLocal<Proxy?> Chosen = new();

	private readonly ConcurrentDictionary<Uri, NetworkCredential> _credentials = new();

	public ContextProxy() => Credentials = new ByAddress(this);

	public static Proxy? Current
	{
		get => Chosen.Value;
		set => Chosen.Value = value;
	}

	public ICredentials? Credentials { get; set; }

	public Uri? GetProxy(Uri destination)
	{
		if (Current is not { } proxy)
			return HttpClient.DefaultProxy.GetProxy(destination);

		if (proxy.User is not null)
			_credentials[proxy.Address] = new NetworkCredential(proxy.User, proxy.Password);

		return proxy.Address;
	}

	public bool IsBypassed(Uri host) => Current is null && HttpClient.DefaultProxy.IsBypassed(host);

	private sealed class ByAddress(ContextProxy owner) : ICredentials
	{
		public NetworkCredential? GetCredential(Uri uri, string authType)
			=> owner._credentials.GetValueOrDefault(uri) ?? HttpClient.DefaultProxy.Credentials?.GetCredential(uri, authType);
	}
}
