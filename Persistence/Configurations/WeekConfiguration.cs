using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Persistence.Configurations;

public class WeekConfiguration : IEntityTypeConfiguration<Week>
{
    public void Configure(EntityTypeBuilder<Week> builder)
    {
        builder.ToTable("Weeks");
        builder.HasKey(w => w.Id);
        builder.Property(w => w.Name).HasMaxLength(50).IsRequired();
        builder.Property(w => w.Status).HasMaxLength(20).HasDefaultValue("DRAFT").IsRequired();
        builder.Property(w => w.Label).HasMaxLength(80);

        builder.HasIndex(w => new { w.SeasonId, w.WeekNumber }).IsUnique();
        builder.HasIndex(w => new { w.SeasonId, w.StageId });
        // Las jornadas de proveedor no repiten (temporada, etapa, etiqueta): defensa contra jornadas duplicadas.
        // Las jornadas de ESPN no tienen etapa (StageId nulo) y quedan fuera del filtro.
        builder.HasIndex(w => new { w.SeasonId, w.StageId, w.Label })
            .IsUnique()
            .HasFilter("\"StageId\" IS NOT NULL");

        builder.HasOne(w => w.Season)
            .WithMany(s => s.Weeks)
            .HasForeignKey(w => w.SeasonId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(w => w.Stage)
            .WithMany(s => s.Weeks)
            .HasForeignKey(w => w.StageId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
