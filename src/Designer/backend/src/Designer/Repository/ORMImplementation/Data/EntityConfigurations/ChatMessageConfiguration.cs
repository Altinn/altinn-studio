using Altinn.Studio.Designer.Repository.ORMImplementation.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Altinn.Studio.Designer.Repository.ORMImplementation.Data.EntityConfigurations;

public class ChatMessageConfiguration : IEntityTypeConfiguration<ChatMessageDbModel>
{
    public void Configure(EntityTypeBuilder<ChatMessageDbModel> builder)
    {
        builder.ToTable("chat_messages", "designer");

        builder.HasKey(e => e.Id);

        builder.HasOne<ChatThreadDbModel>().WithMany().HasForeignKey(e => e.ThreadId).OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(e => e.ThreadId, "idx_chat_messages_thread_id");

        builder.Property(e => e.Id).HasColumnType("uuid").HasColumnName("id").IsRequired();

        builder.Property(e => e.ThreadId).HasColumnType("uuid").HasColumnName("thread_id").IsRequired();

        builder.Property(e => e.CreatedAt).HasColumnType("timestamptz").HasColumnName("created_at").IsRequired();

        builder.Property(e => e.Role).HasColumnType("integer").HasColumnName("role").IsRequired();

        builder.Property(e => e.Content).HasColumnType("character varying").HasColumnName("content").IsRequired();

        builder.Property(e => e.AllowAppChanges).HasColumnType("boolean").HasColumnName("allow_app_changes");

        builder.PrimitiveCollection(e => e.FilesChanged).HasColumnType("text[]").HasColumnName("files_changed");

        builder
            .PrimitiveCollection(e => e.AttachmentFileNames)
            .HasColumnType("text[]")
            .HasColumnName("attachment_file_names");

        builder.Property(e => e.Sources).HasColumnType("jsonb").HasColumnName("sources");

        builder
            .Property(e => e.AttachmentInstructionFlagged)
            .HasColumnType("boolean")
            .HasColumnName("attachment_instruction_flagged");

        builder.Property(e => e.TraceId).HasColumnType("character varying").HasColumnName("trace_id");

        builder.Property(e => e.EventId).HasColumnType("character varying").HasColumnName("event_id");

        builder.Property(e => e.FeedbackThumbsUp).HasColumnType("boolean").HasColumnName("feedback_thumbs_up");

        builder
            .HasIndex(e => new { e.ThreadId, e.EventId }, "idx_chat_messages_thread_id_event_id")
            .IsUnique()
            .HasFilter("event_id IS NOT NULL");
    }
}
