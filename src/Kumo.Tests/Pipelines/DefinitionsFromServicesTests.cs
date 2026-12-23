using System.Collections.Concurrent;
using Kumo.Abstractions.Processing;
using Kumo.Abstractions.Storage;
using Kumo.Fetching;
using Kumo.Pipelines;
using Kumo.Running;
using Kumo.Sinks;
using Kumo.Storage.EntityFramework;
using Kumo.Storage.Sqlite;
using Kumo.Tests.Fetching;
using Microsoft.Extensions.DependencyInjection;
using static Kumo.Tests.Fetching.FakeHttp;
using Title = Kumo.Tests.Running.KumoRunnerTests.Title;
using TitlePage = Kumo.Tests.Running.KumoRunnerTests.TitlePage;

namespace Kumo.Tests.Pipelines;

public sealed class DefinitionsFromServicesTests
{
	private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(20);

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	[Fact]
	public async Task A_definition_takes_its_settings_from_di_and_is_made_once()
	{
		var http = new FakeHttp().On("https://shop.test/from-settings", Ok("<h1>configured</h1>"));
		var settings = new ShopSettings("https://shop.test/from-settings", http);
		await using var provider = await BuildAsync(services => services.AddSingleton(settings));
		var runner = provider.GetRequiredService<IKumoRunner>();

		var first = await runner.RunAsync<ShopFromSettings>(Token);
		await runner.RunAsync<ShopFromSettings>(Token);

		Assert.Equal(RunStatus.Completed, first.Status);
		Assert.Equal(["configured", "configured"], settings.Sink.Items);
		Assert.Equal(1, settings.Made);
	}

	[Fact]
	public async Task A_missing_dependency_fails_when_the_pipelines_are_first_needed()
	{
		await using var provider = await BuildAsync(_ => { });

		var error = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IKumoRunner>());

		Assert.Contains(nameof(ShopSettings), error.Message, StringComparison.Ordinal);
	}

	private static async Task<ServiceProvider> BuildAsync(Action<IServiceCollection> extra)
	{
		var services = new ServiceCollection()
			.AddSingleton(new KumoOptions { PollInterval = Poll })
			.AddSingleton(new DomainRateLimiterOptions { MinDelay = TimeSpan.Zero })
			.AddKumoSqliteInMemory()
			.AddKumo(k => k.AddPipeline<ShopFromSettings>());
		extra(services);
		var provider = services.BuildServiceProvider();

		await provider.MigrateKumoAsync(Token);
		return provider;
	}

	internal sealed class ShopSettings(string start, FakeHttp http)
	{
		private int _made;

		public string Start => start;

		public FakeHttp Http => http;

		public TitleSink Sink { get; } = new();

		public int Made => _made;

		public void Making() => Interlocked.Increment(ref _made);
	}

	internal sealed class ShopFromSettings : IPipelineDefinition
	{
		private readonly ShopSettings _settings;

		public ShopFromSettings(ShopSettings settings)
		{
			_settings = settings;
			settings.Making();
		}

		public string StableName => "shop";

		public void Define(PipelineBuilder pipeline)
			=> pipeline.Site("shop", s =>
				{
					s.PollInterval = Poll;
					s.SetHttpHandler(() => new Shared(_settings.Http)).Start<TitlePage>(_settings.Start);
				})
				.Select("titles", (TitlePage page) => new Title(page.Title))
				.SaveTo(_settings.Sink);
	}

	public sealed class TitleSink : ItemSink<Title>
	{
		private readonly ConcurrentQueue<string> _items = new();

		public IReadOnlyList<string> Items => [.. _items];

		protected override ValueTask WriteAsync(Title item, ItemOrigin origin, CancellationToken cancellationToken)
		{
			_items.Enqueue(item.Value);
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
