using Kumo.Storage.EntityFramework.Entities;
using Microsoft.EntityFrameworkCore;

namespace Kumo.Storage.EntityFramework;

/// <summary>Append-only journals numbered from 1 per stage, and consumer offsets. Single SQL statements.</summary>
internal static class Journal
{
	/// <summary>Takes the next number of the stage: the last one plus 1.</summary>
	public static Task AppendAsync(KumoDbContext context, StageItemEntity item, CancellationToken cancellationToken)
		=> context.Database.ExecuteSqlAsync(
			$"""
			INSERT INTO "StageItems" ("RunId", "Stage", "Seq", "Type", "Payload", "ParentStage", "ParentSeq")
			SELECT {item.RunId}, {item.Stage}, COALESCE(MAX("Seq"), 0) + 1, {item.Type}, {item.Payload}, {item.ParentStage}, {item.ParentSeq}
			FROM "StageItems" WHERE "RunId" = {item.RunId} AND "Stage" = {item.Stage}
			""",
			cancellationToken);

	public static Task CommitOffsetAsync(KumoDbContext context, StageOffsetEntity offset, CancellationToken cancellationToken)
		=> context.Database.ExecuteSqlAsync(
			$"""
			INSERT INTO "StageOffsets" ("RunId", "Consumer", "Partition", "LastSeq")
			VALUES ({offset.RunId}, {offset.Consumer}, {offset.Partition}, {offset.LastSeq})
			ON CONFLICT ("RunId", "Consumer", "Partition") DO UPDATE SET "LastSeq" = excluded."LastSeq"
			""",
			cancellationToken);
}
