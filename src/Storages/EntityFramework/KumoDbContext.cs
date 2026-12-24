using Kumo.Storage.EntityFramework.Entities;
using Microsoft.EntityFrameworkCore;

namespace Kumo.Storage.EntityFramework;

public sealed class KumoDbContext(DbContextOptions<KumoDbContext> options) : DbContext(options)
{
	internal DbSet<RunEntity> Runs => Set<RunEntity>();

	internal DbSet<RequestEntity> Requests => Set<RequestEntity>();

	internal DbSet<StageItemEntity> StageItems => Set<StageItemEntity>();

	internal DbSet<StageOffsetEntity> StageOffsets => Set<StageOffsetEntity>();

	internal DbSet<RawBodyEntity> RawBodies => Set<RawBodyEntity>();

	internal DbSet<FailureEntity> Failures => Set<FailureEntity>();

	internal DbSet<RetentionCheckEntity> RetentionChecks => Set<RetentionCheckEntity>();

	protected override void OnModelCreating(ModelBuilder modelBuilder)
	{
		modelBuilder.Entity<RunEntity>(run =>
		{
			run.HasKey(r => r.Id);
			run.HasIndex(r => new { r.Pipeline, r.StartedAt });
		});

		modelBuilder.Entity<RequestEntity>(request =>
		{
			request.HasKey(r => r.Id);
			request.HasOne<RunEntity>().WithMany().HasForeignKey(r => r.RunId).OnDelete(DeleteBehavior.Cascade);
			request.HasIndex(r => new { r.RunId, r.Site, r.Fingerprint }).IsUnique();
			// Matches the lease order, so leasing reads the index without sorting.
			request.HasIndex(r => new { r.RunId, r.Site, r.Status, r.Priority, r.Depth, r.Id })
				.IsDescending(false, false, false, true, true, false);
		});

		modelBuilder.Entity<StageItemEntity>(item =>
		{
			item.HasKey(i => new { i.RunId, i.Stage, i.Seq });
			item.HasOne<RunEntity>().WithMany().HasForeignKey(i => i.RunId).OnDelete(DeleteBehavior.Cascade);
		});

		modelBuilder.Entity<StageOffsetEntity>(offset =>
		{
			offset.HasKey(o => new { o.RunId, o.Consumer, o.Partition });
			offset.HasOne<RunEntity>().WithMany().HasForeignKey(o => o.RunId).OnDelete(DeleteBehavior.Cascade);
		});

		modelBuilder.Entity<FailureEntity>(failure =>
		{
			failure.HasKey(f => f.Id);
			failure.HasOne<RunEntity>().WithMany().HasForeignKey(f => f.RunId).OnDelete(DeleteBehavior.Cascade);
			failure.HasIndex(f => new { f.RunId, f.Id });
		});

		modelBuilder.Entity<RetentionCheckEntity>(check => check.HasKey(c => c.Pipeline));

		modelBuilder.Entity<RawBodyEntity>(body =>
		{
			body.HasKey(b => b.Key);
			body.HasOne<RunEntity>().WithMany().HasForeignKey(b => b.RunId).OnDelete(DeleteBehavior.Cascade);
		});
	}
}
