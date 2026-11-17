using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Persistence.Configurations;

public class CompetitionStageConfiguration : IEntityTypeConfiguration<CompetitionStage>
{
    public void Configure(EntityTypeBuilder<CompetitionStage> builder)
    {
        builder.ToTable("CompetitionStages");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Name).HasMaxLength(150).IsRequired();
        builder.Property(s => s.Kind).HasMaxLength(20).IsRequired();
        builder.Property(s => s.FirstMatchUtc).IsRequired(false);
        builder.Property(s => s.LastMatchUtc).IsRequired(false);

        builder.HasIndex(s => new { s.SeasonId, s.ProviderTournamentId }).IsUnique();

        builder.HasOne(s => s.Season)
            .WithMany()
            .HasForeignKey(s => s.SeasonId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
