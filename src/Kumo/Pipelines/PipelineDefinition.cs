using Kumo.Fetching;

namespace Kumo.Pipelines;

internal sealed record PipelineDefinition(
	string Name,
	IReadOnlyList<SiteOptions> Sites,
	IReadOnlyList<StepDefinition> Steps,
	RetentionPolicy Retention);
