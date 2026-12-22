using Kumo.Pipelines;

namespace Kumo.Running;

/// <summary>Which sites and steps are complete; a stage never becomes incomplete again.</summary>
internal sealed class StageTracker
{
	private readonly Dictionary<StageKey, TaskCompletionSource> _stages;

	public StageTracker(PipelineDefinition pipeline)
	{
		_stages = pipeline.Sites.Select(s => StageKey.OfSite(s.Name))
			.Concat(pipeline.Steps.Select(s => StageKey.OfStep(s.Name)))
			.ToDictionary(k => k, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
	}

	public bool AllComplete => _stages.Values.All(s => s.Task.IsCompleted);

	public Task Completion(StageKey stage) => _stages[stage].Task;

	public bool IsComplete(StageKey stage) => _stages[stage].Task.IsCompleted;

	public void Complete(StageKey stage) => _stages[stage].TrySetResult();
}
