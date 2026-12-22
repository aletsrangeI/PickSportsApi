using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Persistence.Configurations;

/// <summary>SPEC-030: bandeja in-app. Toda notificacion deja un item, se haya empujado o no.</summary>
public class NotificationInboxItemConfiguration : IEntityTypeConfiguration<NotificationInboxItem>
{
    public void Configure(EntityTypeBuilder<NotificationInboxItem> builder)
    {
        builder.ToTable("NotificationInboxItems");
        builder.HasKey(i => i.Id);

        builder.Property(i => i.Category).IsRequired().HasMaxLength(20);
        builder.Property(i => i.GroupKey).IsRequired().HasMaxLength(120);
        builder.Property(i => i.QuinielaIdsCsv).IsRequired().HasMaxLength(400);
        builder.Property(i => i.Title).IsRequired().HasMaxLength(200);
        builder.Property(i => i.Message).IsRequired().HasMaxLength(500);
        builder.Property(i => i.Url).HasMaxLength(300);
        builder.Property(i => i.DataJson).HasColumnType("text");
        builder.Property(i => i.PushState).IsRequired().HasMaxLength(20);
        builder.Property(i => i.DecisionReason).IsRequired().HasMaxLength(40);
        builder.Property(i => i.DateLocal).IsRequired().HasMaxLength(20);

        // Bandeja: no leidos primero por usuario; pushes del dia; consolidacion por GroupKey.
        builder.HasIndex(i => new { i.UserId, i.ReadUtc, i.CreatedUtc });
        builder.HasIndex(i => new { i.UserId, i.PushState, i.CreatedUtc });
        builder.HasIndex(i => new { i.UserId, i.Category, i.DateLocal });
        builder.HasIndex(i => new { i.UserId, i.GroupKey });

        builder.HasOne(i => i.User)
            .WithMany()
            .HasForeignKey(i => i.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
