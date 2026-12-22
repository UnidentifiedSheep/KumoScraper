using System.Runtime.CompilerServices;
using Kumo.Abstractions.Http;
using Kumo.Abstractions.Processing;
using Kumo.Pages.Html;
using Kumo.Pipelines;
using Kumo.Running;
using Kumo.Sinks;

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
		Assert.Throws<ArgumentException>(() => new KumoBuilder().AddPipeline("a", _ => { }).AddPipeline("a", _ => { }));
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
	public void Registered_types_are_in_the_registry()
	{
		var builder = new KumoBuilder().AddPipeline("test", p => p.Site("shop")).RegisterType<Unused>();

		Assert.Contains(typeof(Unused), KumoTypes.Create(builder.Build(), builder.Types).Types);
	}

	[Fact]
	public void Add_kumo_twice_fails()
	{
		var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection().AddKumo(k => k.AddPipeline("a", _ => { }));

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

	private static PipelineDefinition Build(Action<PipelineBuilder> configure)
		=> Assert.Single(new KumoBuilder().AddPipeline("test", configure).Build());

	public sealed class TitlePage : HtmlPage
	{
		public string Title => Document.RequiredText("h1");
	}

	public sealed record Unused(int Value);

	public sealed class TitleSink : ISink<Title>
	{
		public ValueTask WriteAsync(Title item, CancellationToken cancellationToken) => ValueTask.CompletedTask;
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

	public sealed class NullSink : ISink<Shout>
	{
		public ValueTask WriteAsync(Shout item, CancellationToken cancellationToken) => ValueTask.CompletedTask;
	}
}
