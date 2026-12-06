using Humans.Google.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Humans.Google.Data.Configurations;

internal sealed class DriveSyncRejectionConfiguration : IEntityTypeConfiguration<DriveSyncRejection>
{
    public void Configure(EntityTypeBuilder<DriveSyncRejection> builder)
    {
        builder.ToTable("google_drive_sync_rejections");
        builder.HasKey(r => r.FolderId);
        builder.Property(r => r.FolderId).HasMaxLength(256).IsRequired();
        builder.Property(r => r.RejectedAt).IsRequired();
    }
}
