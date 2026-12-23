using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Kumo.Abstractions.Failures;
using Kumo.Abstractions.Http;
using Kumo.Abstractions.Processing;
using Kumo.Abstractions.Serialization;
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

namespace Kumo.Tests.Running;

public sealed class ProcessContextTests
{
	private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(20);

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	[Fact]
	public async Task Processor_over_pages_gets_its_origin_and_the_key_survives_reprocessing()
	{
		var seen = new Seen();
		await using var provider = await BuildAsync(
			p => Site(p, "a", "b").Process<KeyedTitles, Title>().SaveTo(new Nothing()),
			services => services.AddSingleton(seen));
		var runner = provider.GetRequiredService<IKumoRunner>();
		var stage = PageJournal.StageOf(provider.GetRequiredService<TypeRegistry>(), "shop", typeof(TitlePage));

		var run = await runner.RunAsync("test", Token);
		var first = seen.Contexts.Select(c => c.Key).Order().ToList();
		await runner.ReprocessAsync(run.Id, nameof(KeyedTitles), Token);

		Assert.All(seen.Contexts, c => Assert.Equal((run.Id, stage, "test", nameof(KeyedTitles), 1), (c.Origin.RunId, c.Origin.Stage, c.Pipeline, c.Step, c.Attempt)));
		Assert.Equal(2, first.Count);
		Assert.Equal(first, seen.Contexts.Skip(2).Select(c => c.Key).Order());
	}

	[Fact]
	public async Task Retry_of_the_same_input_counts_the_attempt_and_keeps_the_key()
	{
		var seen = new Seen { FailFirst = true };
		await using var provider = await BuildAsync(
			p => Site(p, "a").Process<KeyedTitles, Title>().SaveTo(new Nothing()),
			services => services.AddSingleton(seen).AddSingleton<IKumoExceptionHandler>(new RetryAtOnce()));

		await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);

		Assert.Equal([1, 2], seen.Contexts.Select(c => c.Attempt));
		Assert.Single(seen.Contexts.Select(c => c.Key).Distinct());
	}

	[Fact]
	public async Task Navigator_can_take_a_context_too()
	{
		var seen = new Seen();
		var http = new FakeHttp().On("https://shop.test/a", Ok("<h1>a</h1>")).On("https://shop.test/next", Ok("<h1>next</h1>"));
		await using var provider = await BuildAsync(
			p => p.Site("shop", s => Configure(s, http).Start<TitlePage>("https://shop.test/a")).Navigate<KeyedLinks>(),
			services => services.AddSingleton(seen));

		await provider.GetRequiredService<IKumoRunner>().RunAsync("test", Token);

		Assert.Equal(1, http.CallsTo("https://shop.test/next"));
		Assert.Equal(2, seen.Contexts.Count);
		Assert.All(seen.Contexts, c => Assert.Equal(nameof(KeyedLinks), c.Step));
	}

	[Fact]
	public void Outside_a_pipeline_the_context_is_passed_by_hand()
	{
		IProcessor<TitlePage, Title> processor = new KeyedTitles(new Seen());

		Assert.Throws<InvalidOperationException>(() => processor.ProcessAsync(new TitlePage(), Token));
	}

	private static SiteBuilder Site(PipelineBuilder pipeline, params string[] titles)
		=> pipeline.Site("shop", s =>
		{
			var http = new FakeHttp();
			foreach (var title in titles)
			{
				http.On($"https://shop.test/{title}", Ok($"<h1>{title}</h1>"));
				s.Start<TitlePage>($"https://shop.test/{title}");
			}

			Configure(s, http);
		});

	private static SiteOptions Configure(SiteOptions site, FakeHttp http)
	{
		site.PollInterval = Poll;
		return site.SetHttpHandler(() => new Shared(http));
	}

	private static async Task<ServiceProvider> BuildAsync(Action<PipelineBuilder> pipeline, Action<IServiceCollection> extra)
	{
		var services = new ServiceCollection()
			.AddSingleton(new KumoOptions { PollInterval = Poll })
			.AddSingleton(new DomainRateLimiterOptions { MinDelay = TimeSpan.Zero })
			.AddKumoSqliteInMemory()
			.AddKumo(k => k.AddPipeline("test", pipeline));
		extra(services);
		var provider = services.BuildServiceProvider();

		await provider.MigrateKumoAsync(Token);
		return provider;
	}

	public sealed class Seen
	{
		private readonly ConcurrentQueue<ProcessContext> _contexts = new();
		private int _failed;

		public bool FailFirst { get; init; }

		public IReadOnlyList<ProcessContext> Contexts => [.. _contexts];

		public void Add(ProcessContext context)
		{
			_contexts.Enqueue(context);
			if (FailFirst && Interlocked.Exchange(ref _failed, 1) == 0)
				throw new IOException("first try fails");
		}
	}

	public sealed class KeyedTitles(Seen seen) : ContextProcessor<TitlePage, Title>
	{
		public override async IAsyncEnumerable<Title> ProcessAsync(
			TitlePage input,
			ProcessContext context,
			[EnumeratorCancellation] CancellationToken cancellationToken)
		{
			seen.Add(context);
			yield return new Title(context.Key);
			await Task.CompletedTask;
		}
	}

	public sealed class KeyedLinks(Seen seen) : ContextProcessor<TitlePage, Request>
	{
		public override async IAsyncEnumerable<Request> ProcessAsync(
			TitlePage input,
			ProcessContext context,
			[EnumeratorCancellation] CancellationToken cancellationToken)
		{
			seen.Add(context);
			if (input.Title == "a")
				yield return Request.Get<TitlePage>("/next");

			await Task.CompletedTask;
		}
	}

	private sealed class Nothing : ItemSink<Title>
	{
		protected override ValueTask WriteAsync(Title item, ItemOrigin origin, CancellationToken cancellationToken) => ValueTask.CompletedTask;
	}

	private sealed class RetryAtOnce : IKumoExceptionHandler
	{
		public ValueTask<FailureDecision> HandleAsync(KumoFailure failure, CancellationToken cancellationToken)
			=> ValueTask.FromResult(FailureDecision.Retry(TimeSpan.Zero));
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
