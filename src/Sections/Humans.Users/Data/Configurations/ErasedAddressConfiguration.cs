using Humans.Users.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Humans.Users.Data.Configurations;

internal sealed class ErasedAddressConfiguration : IEntityTypeConfiguration<ErasedAddress>
{
    public void Configure(EntityTypeBuilder<ErasedAddress> builder)
    {
        builder.ToTable("erased_addresses");
        builder.HasKey(e => e.Fingerprint);
        builder.Property(e => e.Fingerprint).HasMaxLength(32);
        builder.Property(e => e.ErasedOn).IsRequired();
    }
}
