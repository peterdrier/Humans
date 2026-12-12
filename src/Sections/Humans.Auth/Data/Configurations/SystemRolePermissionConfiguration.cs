using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Humans.Auth.Domain;

namespace Humans.Auth.Data.Configurations;

internal sealed class SystemRolePermissionConfiguration : IEntityTypeConfiguration<SystemRolePermission>
{
    public void Configure(EntityTypeBuilder<SystemRolePermission> builder)
    {
        builder.ToTable("auth_role_permissions");

        builder.HasKey(p => p.Id);

        builder.Property(p => p.RoleName)
            .HasMaxLength(256)
            .IsRequired();

        builder.Property(p => p.PermissionKey)
            .HasMaxLength(256)
            .IsRequired();
    }
}
