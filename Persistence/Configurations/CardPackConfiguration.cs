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

        // Un sobre por jornada y miembro: la garantía real contra dobles sobres.
        builder.HasIndex(p => new { p.QuinielaId, p.MemberId, p.WeekId }).IsUnique();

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
