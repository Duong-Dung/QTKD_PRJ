using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Qtkd.Modules.Contracts.Entities;

namespace Qtkd.Modules.Contracts.Persistence.Configurations;

public class AttachmentAnnotationConfiguration : IEntityTypeConfiguration<AttachmentAnnotation>
{
    public void Configure(EntityTypeBuilder<AttachmentAnnotation> builder)
    {
        builder.ToTable("attachment_annotations", table =>
        {
            table.HasCheckConstraint("ck_attachment_annotations_page_positive", "page_number >= 1");
            table.HasCheckConstraint("ck_attachment_annotations_pos_x", "pos_x >= 0 AND pos_x <= 100");
            table.HasCheckConstraint("ck_attachment_annotations_pos_y", "pos_y >= 0 AND pos_y <= 100");
            table.HasCheckConstraint("ck_attachment_annotations_width", "width IS NULL OR (width > 0 AND width <= 100)");
            table.HasCheckConstraint("ck_attachment_annotations_height", "height IS NULL OR (height > 0 AND height <= 100)");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.PageNumber).IsRequired().HasDefaultValue(1);
        builder.Property(x => x.PosX).HasPrecision(6, 3).IsRequired();
        builder.Property(x => x.PosY).HasPrecision(6, 3).IsRequired();
        builder.Property(x => x.Width).HasPrecision(6, 3);
        builder.Property(x => x.Height).HasPrecision(6, 3);
        builder.Property(x => x.Content).HasMaxLength(1000).IsRequired();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.AuthorUserId).IsRequired();
        builder.Property(x => x.AuthorName).HasMaxLength(200).IsRequired();
        builder.Property(x => x.ResolvedByName).HasMaxLength(200);

        builder.HasOne(x => x.Attachment)
            .WithMany(x => x.Annotations)
            .HasForeignKey(x => x.AttachmentId)
            .OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("fk_attachment_annotations_contract_attachments_attachment_id");

        builder.HasIndex(x => x.AttachmentId).HasDatabaseName("ix_attachment_annotations_attachment_id");
        builder.HasIndex(x => x.ContractId).HasDatabaseName("ix_attachment_annotations_contract_id");
        builder.HasIndex(x => x.AddendumId).HasDatabaseName("ix_attachment_annotations_addendum_id");
    }
}
