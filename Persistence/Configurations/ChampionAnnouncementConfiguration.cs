using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Persistence.Configurations;

public class ChampionAnnouncementConfiguration : IEntityTypeConfiguration<ChampionAnnouncement>
{
    public void Configure(EntityTypeBuilder<ChampionAnnouncement> builder)
    {
        builder.ToTable("ChampionAnnouncements");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Kind).HasMaxLength(24).IsRequired();
        builder.Property(a => a.AnnouncedAt).IsRequired();
        builder.Property(a => a.Recipients).IsRequired();

        builder.HasIndex(a => new { a.QuinielaId, a.SeasonId, a.Kind }).IsUnique();

        builder.HasOne(a => a.Quiniela).WithMany().HasForeignKey(a => a.QuinielaId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(a => a.Season).WithMany().HasForeignKey(a => a.SeasonId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(a => a.ChampionMember).WithMany().HasForeignKey(a => a.ChampionMemberId).OnDelete(DeleteBehavior.Restrict);
    }
}
