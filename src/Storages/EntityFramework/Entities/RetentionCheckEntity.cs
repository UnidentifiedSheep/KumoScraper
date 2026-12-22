namespace Kumo.Storage.EntityFramework.Entities;

/// <summary>When the retention of a pipeline last ran, so restarts do not run it again too soon.</summary>
internal sealed class RetentionCheckEntity
{
	public RetentionCheckEntity(string pipeline, DateTimeOffset checkedAt)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(pipeline);

		Pipeline = pipeline;
		CheckedAt = checkedAt.UtcTicks;
	}

	private RetentionCheckEntity() => Pipeline = null!;

	public string Pipeline { get; private set; }

	public long CheckedAt { get; private set; }
}
