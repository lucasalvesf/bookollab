using Bookollab.Api.Domain.Communities;
using Bookollab.Api.Domain.Moderation;
using Bookollab.Api.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Bookollab.Api.Infrastructure.Configurations;

internal sealed class ReportConfiguration : IEntityTypeConfiguration<Report>
{
    public void Configure(EntityTypeBuilder<Report> b)
    {
        b.Property(r => r.TargetKind).HasConversion<string>().HasMaxLength(20);
        b.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(r => r.Reason).HasMaxLength(1000);
        b.Property(r => r.TargetLabel).HasMaxLength(200);
        b.Property(r => r.Resolution).HasMaxLength(1000);
        b.HasIndex(r => new { r.CommunityId, r.Status, r.CreatedAt });
        b.HasOne<Community>().WithMany().HasForeignKey(r => r.CommunityId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<User>().WithMany().HasForeignKey(r => r.ReporterUserId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ModerationEntryConfiguration : IEntityTypeConfiguration<ModerationEntry>
{
    public void Configure(EntityTypeBuilder<ModerationEntry> b)
    {
        b.Property(e => e.Kind).HasConversion<string>().HasMaxLength(20);
        b.Property(e => e.Reason).HasMaxLength(1000);
        b.HasIndex(e => new { e.CommunityId, e.CreatedAt });
        b.HasOne<Community>().WithMany().HasForeignKey(e => e.CommunityId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class CommunityBanConfiguration : IEntityTypeConfiguration<CommunityBan>
{
    public void Configure(EntityTypeBuilder<CommunityBan> b)
    {
        b.HasKey(x => new { x.CommunityId, x.UserId });
        b.Property(x => x.Reason).HasMaxLength(1000);
        b.HasOne<Community>().WithMany().HasForeignKey(x => x.CommunityId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}
