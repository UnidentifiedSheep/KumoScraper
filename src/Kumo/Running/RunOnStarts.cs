namespace Kumo.Running;

/// <summary>The pipelines <c>RunOnStart</c> named, so DI holds a type of its own rather than a bare list.</summary>
internal sealed class RunOnStarts(IReadOnlyList<RunOnStartOptions> all)
{
	public IReadOnlyList<RunOnStartOptions> All { get; } = all;
}
