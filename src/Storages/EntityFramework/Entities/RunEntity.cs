using Kumo.Abstractions.Storage;

namespace Kumo.Storage.EntityFramework.Entities;

internal sealed class RunEntity
{
	public RunEntity(string pipeline, DateTimeOffset startedAt, string? definition)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(pipeline);

		Id = Guid.NewGuid();
		Pipeline = pipeline;
		Status = RunStatus.Running;
		StartedAt = startedAt.UtcTicks;
		Definition = definition;
	}

	private RunEntity() => Pipeline = null!;

	public Guid Id { get; private set; }

	public string Pipeline { get; private set; }

	public RunStatus Status { get; private set; }

	/// <summary>UTC ticks: sortable in every provider.</summary>
	public long StartedAt { get; private set; }

	public long? FinishedAt { get; private set; }

	public bool Pinned { get; private set; }

	public bool Incompatible { get; private set; }

	public string? Definition { get; private set; }

	public static long? FinishedAtFor(RunStatus status, DateTimeOffset now) => status == RunStatus.Running ? null : now.UtcTicks;

	public RunInfo ToInfo() => new(Id, Pipeline, Status, Ticks.ToTime(StartedAt), Ticks.ToTime(FinishedAt), Pinned, Incompatible, Definition);
}
