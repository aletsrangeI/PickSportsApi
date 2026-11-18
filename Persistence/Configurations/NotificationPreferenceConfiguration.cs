using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Persistence.Configurations;

/// <summary>SPEC-030: preferencias de notificacion por usuario (0 o 1 fila).</summary>
public class NotificationPreferenceConfiguration : IEntityTypeConfiguration<NotificationPreference>
{
    public void Configure(EntityTypeBuilder<NotificationPreference> builder)
    {
        builder.ToTable("NotificationPreferences");
        builder.HasKey(p => p.Id);

        builder.Property(p => p.Preset)
            .IsRequired()
            .HasMaxLength(20);

        builder.Property(p => p.ModeDeadline).IsRequired().HasMaxLength(20);
        builder.Property(p => p.ModeWeekOpen).IsRequired().HasMaxLength(20);
        builder.Property(p => p.ModeStandings).IsRequired().HasMaxLength(20);
        builder.Property(p => p.ModeRoundup).IsRequired().HasMaxLength(20);
        builder.Property(p => p.ModeResult).IsRequired().HasMaxLength(20);
        builder.Property(p => p.ModeSocial).IsRequired().HasMaxLength(20);

        // 0 o 1 fila por usuario
        builder.HasIndex(p => p.UserId).IsUnique();

        builder.HasOne(p => p.User)
            .WithMany()
            .HasForeignKey(p => p.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
