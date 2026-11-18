using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Persistence.Configurations;

/// <summary>SPEC-030: nivel de notificacion de un usuario en una quiniela.</summary>
public class QuinielaNotificationSettingConfiguration : IEntityTypeConfiguration<QuinielaNotificationSetting>
{
    public void Configure(EntityTypeBuilder<QuinielaNotificationSetting> builder)
    {
        builder.ToTable("QuinielaNotificationSettings");
        builder.HasKey(s => s.Id);

        builder.Property(s => s.Level)
            .IsRequired()
            .HasMaxLength(20);

        // Una fila por (usuario, quiniela)
        builder.HasIndex(s => new { s.UserId, s.QuinielaId }).IsUnique();

        builder.HasOne(s => s.Quiniela)
            .WithMany()
            .HasForeignKey(s => s.QuinielaId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(s => s.User)
            .WithMany()
            .HasForeignKey(s => s.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
