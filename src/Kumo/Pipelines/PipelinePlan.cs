using Kumo.Fetching;

namespace Kumo.Pipelines;

internal sealed record PipelinePlan(
	string Name,
	IReadOnlyList<SiteOptions> Sites,
	IReadOnlyList<StepDefinition> Steps,
	RetentionPolicy Retention);
