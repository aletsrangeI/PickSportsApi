using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Persistence.Configurations;

public class CardPackConfiguration : IEntityTypeConfiguration<CardPack>
{
    public void Configure(EntityTypeBuilder<CardPack> builder)
    {
        builder.ToTable("CardPacks");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.SetCode).HasMaxLength(20).IsRequired();
        builder.Property(p => p.Kind).HasMaxLength(10).HasDefaultValue(CardPack.KindWeek).IsRequired();

        // Un sobre por jornada, miembro y tipo: la garantía real contra dobles sobres (WEEK y MVP conviven).
        builder.HasIndex(p => new { p.QuinielaId, p.MemberId, p.WeekId, p.Kind }).IsUnique();

        builder.HasOne(p => p.Quiniela)
            .WithMany()
            .HasForeignKey(p => p.QuinielaId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(p => p.Member)
            .WithMany()
            .HasForeignKey(p => p.MemberId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(p => p.Week)
            .WithMany()
            .HasForeignKey(p => p.WeekId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
