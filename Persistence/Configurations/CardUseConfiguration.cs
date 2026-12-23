using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Persistence.Configurations;

public class CardUseConfiguration : IEntityTypeConfiguration<CardUse>
{
    public void Configure(EntityTypeBuilder<CardUse> builder)
    {
        builder.ToTable("CardUses");
        builder.HasKey(u => u.Id);
        builder.Property(u => u.EffectKey).HasMaxLength(20).IsRequired();
        builder.Property(u => u.SelectionJson).HasColumnType("text").IsRequired();
        builder.Property(u => u.InfoJson).HasColumnType("text");

        // Una copia se usa una sola vez, y un miembro usa como máximo una carta por jornada.
        builder.HasIndex(u => u.MemberCardId).IsUnique();
        builder.HasIndex(u => new { u.QuinielaId, u.MemberId, u.WeekId }).IsUnique();
        builder.HasIndex(u => new { u.QuinielaId, u.WeekId });

        builder.HasOne(u => u.Quiniela)
            .WithMany()
            .HasForeignKey(u => u.QuinielaId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(u => u.Member)
            .WithMany()
            .HasForeignKey(u => u.MemberId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(u => u.Week)
            .WithMany()
            .HasForeignKey(u => u.WeekId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(u => u.MemberCard)
            .WithMany()
            .HasForeignKey(u => u.MemberCardId)
            .OnDelete(DeleteBehavior.Cascade);

        // Sin navegación: el partido elegido puede borrarse sin tirar el uso.
        builder.HasOne<Match>()
            .WithMany()
            .HasForeignKey(u => u.MatchId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
