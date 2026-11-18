using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Persistence.Configurations;

public class LiguillaNodeConfiguration : IEntityTypeConfiguration<LiguillaNode>
{
    public void Configure(EntityTypeBuilder<LiguillaNode> builder)
    {
        builder.ToTable("LiguillaNodes");
        builder.HasKey(n => n.Id);

        builder.Property(n => n.Round).HasMaxLength(20).IsRequired();
        builder.Property(n => n.EspnEventGroupKey).HasMaxLength(80);
        builder.Property(n => n.Conference).HasMaxLength(10);
        // SPEC-028 Fase 2: etiqueta visible y aristas entrantes serializadas de la llave de LoL.
        builder.Property(n => n.Label).HasMaxLength(80);
        builder.Property(n => n.IncomingEdgesJson).HasMaxLength(2000);

        builder.HasIndex(n => new { n.SeasonId, n.NodeNumber }).IsUnique();

        builder.HasOne(n => n.Season)
            .WithMany()
            .HasForeignKey(n => n.SeasonId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(n => n.TeamA)
            .WithMany()
            .HasForeignKey(n => n.TeamAId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(n => n.TeamB)
            .WithMany()
            .HasForeignKey(n => n.TeamBId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(n => n.WinnerTeam)
            .WithMany()
            .HasForeignKey(n => n.WinnerTeamId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
