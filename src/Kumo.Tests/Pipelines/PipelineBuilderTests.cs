using System.Runtime.CompilerServices;
using Kumo.Abstractions.Http;
using Kumo.Abstractions.Processing;
using Kumo.Fetching;
using Kumo.Pages.Html;
using Kumo.Pipelines;
using Kumo.Rotation;
using Kumo.Running;
using Kumo.Sinks;
using Microsoft.Extensions.DependencyInjection;

namespace Kumo.Tests.Pipelines;

public sealed class PipelineBuilderTests
{
	[Fact]
	public void Navigator_must_turn_pages_into_requests()
		=> Assert.Throws<ArgumentException>(() => Build(p => p.Site("shop").Navigate<TitleProcessor>()));

	[Fact]
	public void Processor_after_a_site_must_read_pages()
		=> Assert.Throws<ArgumentException>(() => Build(p => p.Site("shop").Process<ShoutProcessor, Shout>()));

	[Fact]
	public void Two_steps_with_one_name_fail()
		=> Assert.Throws<InvalidOperationException>(() => Build(p => p.Site("shop").Navigate<Links>().Navigate<Links>()));

	[Fact]
	public void Sites_and_pipelines_are_unique_by_name()
	{
		Assert.Throws<ArgumentException>(() => Build(p =>
		{
			p.Site("shop");
			p.Site("shop");
		}));
		Assert.Throws<ArgumentException>(() => new KumoBuilder().AddPipeline("a", _ => { }).AddPipeline("a", _ => { }).Build());
	}

	[Fact]
	public void Steps_read_the_journal_of_what_comes_before_them()
	{
		var pipeline = Build(p => p.Site("shop", s => s.Start<TitlePage>("https://shop.test/"))
			.Navigate<Links>()
			.Process<TitleProcessor, Title>()
			.Process<ShoutProcessor, Shout>()
			.SaveTo<NullSink>());

		var steps = pipeline.Steps.ToDictionary(s => s.Name, s => s.Source);
		Assert.Equal(StepSource.Pages("shop", typeof(TitlePage)), steps[nameof(Links)]);
		Assert.Equal(StepSource.Pages("shop", typeof(TitlePage)), steps[nameof(TitleProcessor)]);
		Assert.Equal(StepSource.Output(nameof(TitleProcessor), typeof(Title)), steps[nameof(ShoutProcessor)]);
		Assert.Equal(StepSource.Output(nameof(ShoutProcessor), typeof(Shout)), steps[nameof(NullSink)]);
	}

	[Fact]
	public void Step_name_is_pinned_by_attribute_and_generic_names_are_readable()
	{
		using var sink = new JsonLinesSink<Shout>("unused.jsonl");
		var pipeline = Build(p => p.Site("shop")
			.Process<PinnedTitleProcessor, Title>()
			.Process<ShoutProcessor, Shout>()
			.SaveTo(sink));

		Assert.Equal(["titles", nameof(ShoutProcessor), "JsonLinesSink<Shout>"], pipeline.Steps.Select(s => s.Name));
	}

	[Fact]
	public void Named_wins_and_lets_one_processor_run_twice()
	{
		var pipeline = Build(p =>
		{
			var shop = p.Site("shop");
			shop.Process<PinnedTitleProcessor, Title>(o => o.Named("titles-v2"));
			shop.Process<PinnedTitleProcessor, Title>();
		});

		Assert.Equal(["titles-v2", "titles"], pipeline.Steps.Select(s => s.Name));
	}

	[Fact]
	public void Parents_are_loaded_by_processors_and_not_by_navigators_unless_asked()
	{
		var pipeline = Build(p =>
		{
			var shop = p.Site("shop");
			shop.Navigate<Links>();
			shop.Process<TitleProcessor, Title>();
			shop.Process<TitleProcessor, Title>(o => o.Named("deep").WithParents(2));
			shop.Select("lambda", (TitlePage page) => new Title(page.Title), o => o.WithParents(0));
		});

		Assert.Equal([0, 1, 2, 0], pipeline.Steps.Select(s => s.ParentDepth));
	}

	[Fact]
	public void Parents_make_no_sense_for_steps_that_read_items()
	{
		Assert.Throws<ArgumentException>(() => Build(p => p.Site("shop")
			.Process<TitleProcessor, Title>()
			.Process<ShoutProcessor, Shout>(o => o.WithParents(1))));
		Assert.Throws<ArgumentException>(() => Build(p => p.Site("shop")
			.Process<TitleProcessor, Title>()
			.SaveTo<TitleSink>(o => o.WithParents(1))));
	}

	[Fact]
	public void Lambdas_need_a_name_given_once()
	{
		Assert.Throws<ArgumentException>(() => Build(p => p.Site("shop").Select(" ", (TitlePage page) => new Title(page.Title))));
		Assert.Throws<ArgumentException>(() => Build(p => p.Site("shop")
			.Select("titles", (TitlePage page) => new Title(page.Title), o => o.Named("other"))));
	}

	[Fact]
	public void Lambdas_chain_like_processors()
	{
		var pipeline = Build(p => p.Site("shop")
			.Select("titles", (TitlePage page) => new Title(page.Title))
			.Where("long", t => t.Value.Length > 3)
			.SelectMany("words", t => t.Value.Split(' ').Select(w => new Shout(w)))
			.SaveTo<NullSink>());

		var steps = pipeline.Steps.ToDictionary(s => s.Name, s => s.Source);
		Assert.Equal(StepSource.Pages("shop", typeof(TitlePage)), steps["titles"]);
		Assert.Equal(StepSource.Output("titles", typeof(Title)), steps["long"]);
		Assert.Equal(StepSource.Output("long", typeof(Title)), steps["words"]);
		Assert.Equal(StepSource.Output("words", typeof(Shout)), steps[nameof(NullSink)]);
	}

	[Fact]
	public void Steps_wait_unless_streaming_and_navigators_always_stream()
	{
		var pipeline = Build(p =>
		{
			var shop = p.Site("shop");
			shop.Navigate<Links>();
			shop.Process<TitleProcessor, Title>()
				.Where("all", _ => true, o => o.Streaming())
				.SaveTo<TitleSink>();
		});

		Assert.Equal([true, false, true, false], pipeline.Steps.Select(s => s.Streaming));
	}

	[Fact]
	public void Start_from_is_a_step_named_after_site_and_source()
	{
		var pipeline = Build(p =>
		{
			var titles = p.Site("shop").Process<TitleProcessor, Title>();
			p.Site("cards")
				.StartFrom(titles, t => Request.Get<TitlePage>($"https://cards.test/{t.Value}"))
				.StartFrom(titles, t => [Request.Get<TitlePage>("https://cards.test/all")], o => o.Named("all").Streaming());
		});

		var feeds = pipeline.Steps.OfType<FeedStep>().ToList();
		Assert.Equal(["cards<-TitleProcessor", "all"], feeds.Select(f => f.Name));
		Assert.All(feeds, f => Assert.Equal("cards", f.Site));
		Assert.Equal([false, true], feeds.Select(f => f.Streaming));
	}

	[Fact]
	public void Start_from_the_same_source_twice_needs_a_name()
		=> Assert.Throws<InvalidOperationException>(() => Build(p =>
		{
			var titles = p.Site("shop").Process<TitleProcessor, Title>();
			p.Site("cards")
				.StartFrom(titles, t => Request.Get<TitlePage>("https://cards.test/a"))
				.StartFrom(titles, t => Request.Get<TitlePage>("https://cards.test/b"));
		}));

	[Fact]
	public void A_site_fed_by_its_own_steps_is_a_cycle()
	{
		var error = Assert.Throws<InvalidOperationException>(() => Build(p =>
		{
			var cards = p.Site("cards");
			var titles = cards.Process<TitleProcessor, Title>();
			cards.StartFrom(titles, t => Request.Get<TitlePage>("https://cards.test/a"));
		}));

		Assert.Contains("cards -> TitleProcessor -> cards<-TitleProcessor -> cards", error.Message, StringComparison.Ordinal);
	}

	[Fact]
	public void Start_from_takes_steps_of_its_own_pipeline_only()
	{
		PipelineStage<Title>? foreign = null;
		new KumoBuilder().AddPipeline("other", p => foreign = p.Site("shop").Process<TitleProcessor, Title>()).Build();

		Assert.Throws<ArgumentException>(() => Build(p => p.Site("cards").StartFrom(foreign!, t => Request.Get<TitlePage>("https://cards.test/a"))));
	}

	[Fact]
	public void Parallelism_is_kept_per_step_and_limited()
	{
		var pipeline = Build(p =>
		{
			var shop = p.Site("shop");
			shop.Navigate<Links>(o => o.Parallelism(2));
			shop.Process<TitleProcessor, Title>(o => o.Parallelism(4)).SaveTo<TitleSink>();
		});

		Assert.Equal([2, 4, 1], pipeline.Steps.Select(s => s.Parallelism));
		Assert.Throws<ArgumentOutOfRangeException>(() => Build(p => p.Site("shop").Process<TitleProcessor, Title>(o => o.Parallelism(0))));
		Assert.Throws<ArgumentOutOfRangeException>(() => Build(p => p.Site("shop").Process<TitleProcessor, Title>(o => o.Parallelism(65))));
	}

	[Fact]
	public void Batch_is_for_sinks_and_a_file_sink_has_no_workers_of_its_own()
	{
		Assert.Throws<ArgumentException>(() => Build(p => p.Site("shop").Process<TitleProcessor, Title>(o => o.Batch(10))));
		Assert.Throws<ArgumentException>(() => Build(p => p.Site("shop").Process<TitleProcessor, Title>().SaveTo<CsvSink<Title>>(o => o.Parallelism(2))));
		Assert.Equal(50, Assert.IsType<SinkStep>(Build(p => p.Site("shop").Process<TitleProcessor, Title>().SaveTo<TitleSink>(o => o.Batch(50))).Steps[1]).BatchSize);
	}

	[Fact]
	public void Direct_is_for_sinks_of_pages_one_by_one_unless_batched_and_then_alone()
	{
		var step = Assert.IsType<SinkStep>(Assert.Single(Build(p => p.Site("shop").SaveTo<TitlePage, TitlePageSink>(o => o.Direct().Parallelism(2))).Steps));
		var batched = Assert.IsType<SinkStep>(Assert.Single(Build(p => p.Site("shop").SaveTo<TitlePage, TitlePageSink>(o => o.Direct().Batch(5))).Steps));

		Assert.Equal((true, true, 2, 1), (step.Direct, step.Streaming, step.Parallelism, step.BatchSize));
		Assert.Equal(5, batched.BatchSize);
		Assert.Contains("must be their only direct sink", Assert.Throws<InvalidOperationException>(() => Build(p => p.Site("shop")
			.SaveTo<TitlePage, TitlePageSink>(o => o.Direct().Batch(5))
			.SaveTo<TitlePage, TitlePageSink>(o => o.Direct().Named("copy")))).Message, StringComparison.Ordinal);
		Assert.Throws<ArgumentException>(() => Build(p => p.Site("shop").SaveTo<TitlePage, TitlePageSink>(o => o.Direct().Waiting())));
		Assert.Throws<ArgumentException>(() => Build(p => p.Site("shop").Navigate<Links>(o => o.Direct())));
		Assert.Throws<ArgumentException>(() => Build(p => p.Site("shop").Process<TitleProcessor, Title>(o => o.Direct())));
		Assert.Throws<ArgumentException>(() => Build(p => p.Site("shop").Process<TitleProcessor, Title>().SaveTo<TitleSink>(o => o.Direct())));
	}

	[Fact]
	public void Pages_that_go_to_a_direct_sink_have_no_other_reader()
	{
		var error = Assert.Throws<InvalidOperationException>(() => Build(p =>
		{
			var shop = p.Site("shop");
			shop.Process<TitleProcessor, Title>();
			shop.SaveTo<TitlePage, TitlePageSink>(o => o.Direct());
		}));

		Assert.Contains("'TitleProcessor' reads TitlePage", error.Message, StringComparison.Ordinal);
		Assert.Equal(2, Build(p => p.Site("shop")
			.SaveTo<TitlePage, TitlePageSink>(o => o.Direct())
			.SaveTo<TitlePage, TitlePageSink>(o => o.Direct().Named("copy"))).Steps.Count);
	}

	[Fact]
	public void A_pipeline_can_stream_by_default_and_a_step_can_still_wait()
	{
		var pipeline = Build(p =>
		{
			var shop = p.Streaming().Site("shop");
			shop.Navigate<Links>();
			var titles = shop.Process<TitleProcessor, Title>();
			titles.Process<ShoutProcessor, Shout>(o => o.Waiting());
			titles.SaveTo<TitleSink>();
		});

		Assert.Equal([true, true, false, true], pipeline.Steps.Select(s => s.Streaming));
	}

	[Fact]
	public void Registered_types_are_in_the_registry()
	{
		var builder = new KumoBuilder().AddPipeline("test", p => p.Site("shop")).RegisterType<Unused>();

		var setup = builder.Build();
		Assert.Contains(typeof(Unused), KumoTypes.Create(setup.Pipelines, setup.Types).Types);
	}

	[Fact]
	public void Definition_classes_are_added_by_type_or_instance_and_known_by_type()
	{
		var builder = new KumoBuilder()
			.AddPipeline<ShopDefinition>()
			.AddPipeline(new NamedDefinition("other"))
			.AddPipeline("lambda", p => p.Site("shop"))
			.RunOnStart<ShopDefinition>();

		var setup = builder.Build();
		var pipelines = new KumoPipelines(setup.Pipelines, setup.Definitions);

		Assert.Equal(["lambda", "other", "shop-v1"], pipelines.All.Select(p => p.Name).Order(StringComparer.Ordinal));
		Assert.Equal("shop-v1", pipelines.NameOf<ShopDefinition>());
		Assert.Equal("other", pipelines.NameOf<NamedDefinition>());
		Assert.Equal("shop-v1", Assert.Single(setup.Starts.All).Pipeline);
		Assert.Throws<ArgumentException>(() => pipelines.NameOf<UnusedDefinition>());
	}

	[Fact]
	public void One_definition_class_may_define_several_pipelines_then_runs_by_name()
	{
		var builder = new KumoBuilder().AddPipeline(new NamedDefinition("a")).AddPipeline(new NamedDefinition("b"));
		var setup = builder.Build();
		var pipelines = new KumoPipelines(setup.Pipelines, setup.Definitions);

		Assert.Equal(["a", "b"], pipelines.All.Select(p => p.Name).Order(StringComparer.Ordinal));
		var error = Assert.Throws<ArgumentException>(() => pipelines.NameOf<NamedDefinition>());
		Assert.Contains("defines several pipelines (a, b)", error.Message, StringComparison.Ordinal);
		Assert.Throws<ArgumentException>(() => new KumoBuilder()
			.AddPipeline(new NamedDefinition("a"))
			.AddPipeline(new NamedDefinition("b"))
			.RunOnStart<NamedDefinition>()
			.Build());
	}

	[Fact]
	public void Build_leaves_the_builder_as_it_was()
	{
		var builder = new KumoBuilder().AddPipeline<ShopDefinition>().RunOnStart<ShopDefinition>();

		var first = builder.Build();
		var second = builder.Build();

		Assert.Equal(["shop-v1"], first.Starts.All.Select(s => s.Pipeline));
		Assert.Equal(["shop-v1"], second.Starts.All.Select(s => s.Pipeline));
		Assert.Throws<ArgumentException>(() => new KumoBuilder().AddPipeline<ShopDefinition>().RunOnStart("shop-v1").RunOnStart<ShopDefinition>().Build());
	}

	[Fact]
	public void With_parents_on_items_names_the_step_even_without_named()
	{
		var error = Assert.Throws<ArgumentException>(() => Build(p => p.Site("shop")
			.Process<TitleProcessor, Title>()
			.Process<ShoutProcessor, Shout>(o => o.WithParents(1))));

		Assert.Contains($"'{nameof(ShoutProcessor)}' reads {nameof(Title)}", error.Message, StringComparison.Ordinal);
	}

	[Fact]
	public void Stable_names_must_be_unique_whoever_takes_them()
	{
		var error = Assert.Throws<ArgumentException>(() => new KumoBuilder().AddPipeline<ShopDefinition>().AddPipeline(new NamedDefinition("shop-v1")).Build());
		Assert.Contains("already taken by ShopDefinition", error.Message, StringComparison.Ordinal);

		Assert.Throws<ArgumentException>(() => new KumoBuilder().AddPipeline("shop-v1", _ => { }).AddPipeline<ShopDefinition>().Build());
		Assert.Throws<ArgumentException>(() => new KumoBuilder().AddPipeline<ShopDefinition>().AddPipeline<ShopDefinition>().Build());
		Assert.Throws<ArgumentException>(() => new KumoBuilder().AddPipeline<ShopDefinition>().RunOnStart<UnusedDefinition>().Build());
	}

	[Fact]
	public void Add_kumo_twice_fails()
	{
		var services = new ServiceCollection().AddKumo(k => k.AddPipeline("a", _ => { }));

		Assert.Throws<InvalidOperationException>(() => services.AddKumo(k => k.AddPipeline("b", _ => { })));
	}

	[Fact]
	public void Types_come_from_the_pipeline_and_page_types_from_its_assemblies()
	{
		var pipeline = Build(p => p.Site("shop", s => s.Start<TitlePage>("https://shop.test/"))
			.Navigate<Links>()
			.Process<TitleProcessor, Title>()
			.Process<ShoutProcessor, Shout>()
			.SaveTo<NullSink>());

		var types = KumoTypes.Create([pipeline]).Types;

		Assert.Contains(typeof(TitlePage), types);
		Assert.Contains(typeof(OnlyRequestedPage), types);
		Assert.Contains(typeof(Title), types);
		Assert.Contains(typeof(Shout), types);
		Assert.DoesNotContain(typeof(Request), types);
	}

	[Fact]
	public void Checking_proxies_needs_proxies_and_a_provider_that_takes_a_checker()
	{
		Assert.Contains("has none", CheckFails(s => s.CheckProxies("https://check.test/")), StringComparison.Ordinal);
		Assert.Contains("takes no IProxyChecker", CheckFails(s => s.SetProxyProvider<UncheckedProxies>().CheckProxies<OwnChecker>()), StringComparison.Ordinal);
		Build(p => p.Site("shop", s => s.SetProxies("proxies.json").CheckProxies("https://check.test/")));
		Build(p => p.Site("shop", s => s.SetProxies("proxies.json").CheckProxies<OwnChecker>(o => o.Concurrency = 2)));
	}

	[Fact]
	public void The_http_check_needs_an_http_or_https_url_and_comes_only_with_one()
	{
		Assert.Throws<ArgumentException>(() => new SiteOptions("shop").CheckProxies("ftp://check.test/"));
		Assert.Throws<ArgumentException>(() => new SiteOptions("shop").CheckProxies("/relative"));
		Assert.Contains("CheckProxies(url)", Assert.Throws<ArgumentException>(() => new SiteOptions("shop").CheckProxies<HttpProxyChecker>()).Message, StringComparison.Ordinal);
		Assert.Throws<ArgumentException>(() => new HttpProxyChecker(new Uri("ftp://check.test/"), new SiteHttp(new HttpFetcher(new HttpClient(), new SiteOptions("shop"), TimeProvider.System))));
	}

	private static string CheckFails(Action<SiteOptions> site)
		=> Assert.Throws<InvalidOperationException>(() => Build(p => p.Site("shop", site))).Message;

	private static PipelinePlan Build(Action<PipelineBuilder> configure)
		=> Assert.Single(new KumoBuilder().AddPipeline("test", configure).Build().Pipelines);

	public sealed class TitlePage : HtmlPage
	{
		public string Title => Document.RequiredText("h1");
	}

	public sealed record Unused(int Value);

	public sealed class OwnChecker : IProxyChecker
	{
		public ValueTask<bool> IsAliveAsync(Proxy proxy, CancellationToken cancellationToken) => ValueTask.FromResult(true);
	}

	public sealed class UncheckedProxies : IProxyProvider
	{
		public ValueTask<Proxy> GetProxyAsync(Request request, CancellationToken cancellationToken) => throw new NotSupportedException();
	}

	public sealed class ShopDefinition : IPipelineDefinition
	{
		public string StableName => "shop-v1";

		public void Define(PipelineBuilder pipeline) => pipeline.Site("shop").Process<TitleProcessor, Title>();
	}

	public sealed class NamedDefinition(string name) : IPipelineDefinition
	{
		public string StableName => name;

		public void Define(PipelineBuilder pipeline) => pipeline.Site("shop");
	}

	public sealed class UnusedDefinition : IPipelineDefinition
	{
		public string StableName => "unused";

		public void Define(PipelineBuilder pipeline) => pipeline.Site("shop");
	}

	public sealed class TitleSink : ItemSink<Title>
	{
		protected override ValueTask WriteAsync(Title item, ItemOrigin origin, CancellationToken cancellationToken) => ValueTask.CompletedTask;
	}

	public sealed class TitlePageSink : ItemSink<TitlePage>
	{
		protected override ValueTask WriteAsync(TitlePage item, ItemOrigin origin, CancellationToken cancellationToken) => ValueTask.CompletedTask;
	}

	public sealed class OnlyRequestedPage : HtmlPage;

	public sealed record Title(string Value);

	public sealed record Shout(string Value);

	public sealed class Links : IProcessor<TitlePage, Request>
	{
		public async IAsyncEnumerable<Request> ProcessAsync(TitlePage input, [EnumeratorCancellation] CancellationToken cancellationToken)
		{
			yield return Request.Get<OnlyRequestedPage>("/specs");
			await Task.CompletedTask;
		}
	}

	public sealed class TitleProcessor : IProcessor<TitlePage, Title>
	{
		public async IAsyncEnumerable<Title> ProcessAsync(TitlePage input, [EnumeratorCancellation] CancellationToken cancellationToken)
		{
			yield return new Title("x");
			await Task.CompletedTask;
		}
	}

	[KumoStep("titles")]
	public sealed class PinnedTitleProcessor : IProcessor<TitlePage, Title>
	{
		public async IAsyncEnumerable<Title> ProcessAsync(TitlePage input, [EnumeratorCancellation] CancellationToken cancellationToken)
		{
			yield return new Title("x");
			await Task.CompletedTask;
		}
	}

	public sealed class ShoutProcessor : IProcessor<Title, Shout>
	{
		public async IAsyncEnumerable<Shout> ProcessAsync(Title input, [EnumeratorCancellation] CancellationToken cancellationToken)
		{
			yield return new Shout(input.Value.ToUpperInvariant());
			await Task.CompletedTask;
		}
	}

	public sealed class NullSink : ItemSink<Shout>
	{
		protected override ValueTask WriteAsync(Shout item, ItemOrigin origin, CancellationToken cancellationToken) => ValueTask.CompletedTask;
	}
}
