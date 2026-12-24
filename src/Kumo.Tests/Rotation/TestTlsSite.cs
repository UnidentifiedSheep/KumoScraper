using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Kumo.Tests.Rotation;

/// <summary>An https site on a loopback port with a certificate of its own, answering every request with its name.</summary>
internal sealed class TestTlsSite : IAsyncDisposable
{
	private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
	private readonly CancellationTokenSource _stop = new();
	private readonly X509Certificate2 _certificate;
	private readonly Task _accepting;

	public TestTlsSite(string name, string host)
	{
		Name = name;
		_certificate = Create(host);
		_listener.Start();
		_accepting = AcceptAsync();
	}

	public string Name { get; }

	public IPEndPoint EndPoint => (IPEndPoint)_listener.LocalEndpoint;

	/// <summary>Trust exactly this site's certificate.</summary>
	public bool Trusts(X509Certificate? certificate) => certificate?.GetCertHashString() == _certificate.GetCertHashString();

	public async ValueTask DisposeAsync()
	{
		await _stop.CancelAsync();
		_listener.Stop();
		try
		{
			await _accepting;
		}
		catch (OperationCanceledException)
		{
		}

		_certificate.Dispose();
		_stop.Dispose();
	}

	private static X509Certificate2 Create(string host)
	{
		using var key = RSA.Create(2048);
		var request = new CertificateRequest($"CN={host}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
		var names = new SubjectAlternativeNameBuilder();
		names.AddDnsName(host);
		request.CertificateExtensions.Add(names.Build());
		using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));

		// Loaded again, so the key is usable by a server on every platform.
		return X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pfx), null);
	}

	private async Task AcceptAsync()
	{
		while (true)
		{
			var client = await _listener.AcceptTcpClientAsync(_stop.Token);
			_ = ServeAsync(client);
		}
	}

	private async Task ServeAsync(TcpClient client)
	{
		using (client)
		{
			await using var tls = new SslStream(client.GetStream());
			await tls.AuthenticateAsServerAsync(_certificate);
			using var reader = new StreamReader(tls, Encoding.ASCII, leaveOpen: true);
			while (await reader.ReadLineAsync() is { Length: > 0 })
			{
			}

			var body = Encoding.UTF8.GetBytes($"<h1>{Name}</h1>");
			await tls.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"));
			await tls.WriteAsync(body);
		}
	}
}
