using System.Collections.Concurrent;
using System.Net;

namespace Kumo.Tests.Fetching;

/// <summary>Answers by URL; a URL may have a sequence of answers, the last one repeats.</summary>
internal sealed class FakeHttp : HttpMessageHandler
{
	private readonly ConcurrentDictionary<string, Queue<Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>>> _answers = new();

	public ConcurrentQueue<HttpRequestMessage> Requests { get; } = new();

	public List<string> Bodies { get; } = [];

	public FakeHttp On(string url, params Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>[] answers)
	{
		_answers[url] = new Queue<Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>>(answers);
		return this;
	}

	public int CallsTo(string url) => Requests.Count(r => r.RequestUri?.ToString() == url);

	public static Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Status(
		HttpStatusCode status,
		string body = "",
		params (string Name, string Value)[] headers)
		=> (request, _) =>
		{
			var response = new HttpResponseMessage(status) { Content = new StringContent(body), RequestMessage = request };
			foreach (var (name, value) in headers)
				response.Headers.TryAddWithoutValidation(name, value);

			return Task.FromResult(response);
		};

	public static Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Ok(string body = "<html/>")
		=> Status(HttpStatusCode.OK, body);

	public static Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> RedirectedTo(string url, string body = "<html/>")
		=> (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
		{
			Content = new StringContent(body),
			RequestMessage = new HttpRequestMessage(HttpMethod.Get, url),
		});

	public static Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Throws(Exception exception)
		=> (_, _) => Task.FromException<HttpResponseMessage>(exception);

	public static Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Hangs()
		=> async (_, token) =>
		{
			await Task.Delay(Timeout.Infinite, token);
			throw new InvalidOperationException("unreachable");
		};

	protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
	{
		Requests.Enqueue(request);
		if (request.Content is not null)
		{
			var body = await request.Content.ReadAsStringAsync(cancellationToken);
			lock (Bodies)
				Bodies.Add(body);
		}

		var url = request.RequestUri!.ToString();
		if (!_answers.TryGetValue(url, out var answers))
			return new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request };

		Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer;
		lock (answers)
			answer = answers.Count > 1 ? answers.Dequeue() : answers.Peek();

		return await answer(request, cancellationToken);
	}
}
