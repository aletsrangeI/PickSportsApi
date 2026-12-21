using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Persistence.Configurations;

public class QuinielaChampionCupConfiguration : IEntityTypeConfiguration<QuinielaChampionCup>
{
    public void Configure(EntityTypeBuilder<QuinielaChampionCup> builder)
    {
        builder.ToTable("QuinielaChampionCups");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.CupName).HasMaxLength(60);
        builder.Property(c => c.PunishmentText).HasMaxLength(200);

        builder.HasIndex(c => new { c.QuinielaId, c.SeasonId }).IsUnique();

        builder.HasOne(c => c.Quiniela).WithMany().HasForeignKey(c => c.QuinielaId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(c => c.Season).WithMany().HasForeignKey(c => c.SeasonId).OnDelete(DeleteBehavior.Cascade);
    }
}
