using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Kumo.Abstractions.Processing;
using Kumo.Abstractions.Storage;
using Kumo.Fetching;
using Kumo.Running;
using Kumo.Sinks;
using Kumo.Storage.EntityFramework;
using Kumo.Storage.Sqlite;
using Kumo.Tests.Fetching;
using Microsoft.Extensions.DependencyInjection;
using static Kumo.Tests.Fetching.FakeHttp;
using Title = Kumo.Tests.Running.KumoRunnerTests.Title;
using TitlePage = Kumo.Tests.Running.KumoRunnerTests.TitlePage;

namespace Kumo.Tests.Running;

public sealed class DependencyScopeTests
{
	private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(20);

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	[Fact]
	public async Task Scoped_services_are_one_per_worker_and_disposed_with_the_run()
	{
		var http = new FakeHttp();
		var made = new Made();
		await using var provider = new ServiceCollection()
			.AddSingleton(new KumoOptions { PollInterval = Poll })
			.AddSingleton(new DomainRateLimiterOptions { MinDelay = TimeSpan.Zero })
			.AddSingleton(made)
			.AddScoped<Connection>()
			.AddKumoSqliteInMemory()
			.AddKumo(k => k.AddPipeline("test", p => p.Site("shop", s =>
				{
					s.PollInterval = Poll;
					s.SetHttpHandler(() => new Shared(http));
					for (var i = 0; i < 4; i++)
					{
						http.On($"https://shop.test/{i}", Ok($"<h1>{i}</h1>"));
						s.Start<TitlePage>($"https://shop.test/{i}");
					}
				})
				.Select("titles", (TitlePage page) => new Title(page.Title))
				.SaveTo<ConnectedSink>(o => o.Parallelism(2))))
			.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
		await provider.MigrateKumoAsync(Token);

		var run = await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);

		Assert.Equal(RunStatus.Completed, run.Status);
		Assert.Equal(4, made.Writes.Count);
		Assert.Equal(2, made.Connections.Count);
		Assert.All(made.Connections, c => Assert.True(c.IsDisposed));
	}

	public sealed class Made
	{
		public ConcurrentBag<Connection> Connections { get; } = [];

		public ConcurrentBag<string> Writes { get; } = [];
	}

	public sealed class Connection : IDisposable
	{
		public Connection(Made made) => made.Connections.Add(this);

		public bool IsDisposed { get; private set; }

		public void Dispose() => IsDisposed = true;
	}

	public sealed class ConnectedSink(Connection connection, Made made) : ItemSink<Title>
	{
		protected override ValueTask WriteAsync(Title item, ItemOrigin origin, CancellationToken cancellationToken)
		{
			ObjectDisposedException.ThrowIf(connection.IsDisposed, connection);
			made.Writes.Add(item.Value);
			return ValueTask.CompletedTask;
		}
	}

	private sealed class Shared(HttpMessageHandler inner) : HttpMessageHandler
	{
		private readonly HttpMessageInvoker _invoker = new(inner, disposeHandler: false);

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
			=> _invoker.SendAsync(request, cancellationToken);

		protected override void Dispose(bool disposing)
		{
			if (disposing)
				_invoker.Dispose();

			base.Dispose(disposing);
		}
	}
}
