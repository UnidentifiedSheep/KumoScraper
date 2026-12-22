namespace Kumo.Pipelines;

/// <summary>A pipeline as a class: <c>AddPipeline&lt;T&gt;()</c>, <c>RunAsync&lt;T&gt;()</c>. Built at registration, so without DI.</summary>
public interface IPipelineDefinition
{
	/// <summary>Stored with the runs, so it must not change when the class is renamed.</summary>
	string StableName { get; }

	void Define(PipelineBuilder pipeline);
}
