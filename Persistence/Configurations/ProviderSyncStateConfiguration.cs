using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Persistence.Configurations;

public class ProviderSyncStateConfiguration : IEntityTypeConfiguration<ProviderSyncState>
{
    public void Configure(EntityTypeBuilder<ProviderSyncState> builder)
    {
        builder.ToTable("ProviderSyncStates");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Provider).HasMaxLength(30).IsRequired();
        builder.Property(p => p.LastModifiedCutoffUtc).IsRequired(false);
        builder.Property(p => p.LastRunUtc).IsRequired(false);
        builder.Property(p => p.LastError).HasMaxLength(1000);

        builder.HasIndex(p => p.Provider).IsUnique();
    }
}
