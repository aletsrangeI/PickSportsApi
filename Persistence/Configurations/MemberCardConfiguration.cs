using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Persistence.Configurations;

public class MemberCardConfiguration : IEntityTypeConfiguration<MemberCard>
{
    public void Configure(EntityTypeBuilder<MemberCard> builder)
    {
        builder.ToTable("MemberCards");
        builder.HasKey(c => c.Id);

        // Una carta por posición dentro del sobre: evita que una apertura concurrente duplique espacios.
        builder.HasIndex(c => new { c.CardPackId, c.Slot }).IsUnique();
        builder.HasIndex(c => new { c.QuinielaId, c.MemberId });

        builder.HasOne(c => c.CardPack)
            .WithMany(p => p.Cards)
            .HasForeignKey(c => c.CardPackId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(c => c.Member)
            .WithMany()
            .HasForeignKey(c => c.MemberId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
