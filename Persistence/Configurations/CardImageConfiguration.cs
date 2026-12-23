using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Persistence.Configurations;

public class CardImageConfiguration : IEntityTypeConfiguration<CardImage>
{
    public void Configure(EntityTypeBuilder<CardImage> builder)
    {
        builder.ToTable("CardImages");
        builder.HasKey(i => i.Id);
        builder.Property(i => i.ContentType).HasMaxLength(100).IsRequired();
        builder.Property(i => i.Data).IsRequired();
        builder.Property(i => i.ThumbData).IsRequired();
        builder.Property(i => i.Author).HasMaxLength(200);
        builder.Property(i => i.License).HasMaxLength(100);
        builder.Property(i => i.SourceUrl).HasMaxLength(500);

        builder.HasIndex(i => i.CardNumber).IsUnique();
    }
}
