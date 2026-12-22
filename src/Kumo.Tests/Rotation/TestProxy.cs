using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Kumo.Tests.Rotation;

/// <summary>A plain HTTP proxy that answers by itself with its name, optionally asking for Basic credentials.</summary>
internal sealed class TestProxy : IAsyncDisposable
{
	private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
	private readonly CancellationTokenSource _stop = new();
	private readonly string? _expected;
	private readonly Task _accepting;

	public TestProxy(string name, string? user = null, string? password = null)
	{
		Name = name;
		_expected = user is null ? null : "Basic " + Convert.ToBase64String(Encoding.ASCII.GetBytes($"{user}:{password}"));
		_listener.Start();
		_accepting = AcceptAsync();
	}

	public string Name { get; }

	public Uri Address => new($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}");

	public ConcurrentQueue<string> Served { get; } = new();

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

		_stop.Dispose();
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
			var stream = client.GetStream();
			using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
			var requestLine = await reader.ReadLineAsync();
			string? authorization = null;
			while (await reader.ReadLineAsync() is { Length: > 0 } header)
			{
				if (header.StartsWith("Proxy-Authorization:", StringComparison.OrdinalIgnoreCase))
					authorization = header["Proxy-Authorization:".Length..].Trim();
			}

			if (_expected is not null && authorization != _expected)
			{
				await WriteAsync(stream, "407 Proxy Authentication Required", "Proxy-Authenticate: Basic realm=\"test\"\r\n", "");
				return;
			}

			Served.Enqueue(requestLine!);
			await WriteAsync(stream, "200 OK", "Content-Type: text/html\r\n", $"<h1>{Name}</h1>");
		}
	}

	private static async Task WriteAsync(NetworkStream stream, string status, string headers, string body)
	{
		var content = Encoding.UTF8.GetBytes(body);
		await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\n{headers}Content-Length: {content.Length}\r\nConnection: close\r\n\r\n"));
		await stream.WriteAsync(content);
	}
}
