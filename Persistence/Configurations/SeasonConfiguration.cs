using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Persistence.Configurations;

public class SeasonConfiguration : IEntityTypeConfiguration<Season>
{
    public void Configure(EntityTypeBuilder<Season> builder)
    {
        builder.ToTable("Seasons");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Name).HasMaxLength(100).IsRequired();
        builder.Property(s => s.StartDate).IsRequired(false);
        builder.Property(s => s.EndDate).IsRequired(false);
        builder.Property(s => s.FinishedSilently).HasDefaultValue(false);

        builder.Property(s => s.ProviderSerieId).IsRequired(false);

        // Las temporadas de proveedor (PandaScore) pueden repetir año: LEC tiene Versus, Spring y Summer 2026.
        // El índice por año solo protege a las temporadas que no vienen de proveedor (las de ESPN).
        builder.HasIndex(s => new { s.LeagueId, s.Year, s.SeasonType })
            .IsUnique()
            .HasFilter("\"ProviderSerieId\" IS NULL");
        builder.HasIndex(s => new { s.LeagueId, s.ProviderSerieId })
            .IsUnique()
            .HasFilter("\"ProviderSerieId\" IS NOT NULL");

        builder.HasOne(s => s.League)
            .WithMany(l => l.Seasons)
            .HasForeignKey(s => s.LeagueId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
