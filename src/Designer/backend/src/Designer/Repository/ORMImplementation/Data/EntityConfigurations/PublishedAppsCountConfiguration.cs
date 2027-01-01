using Altinn.Studio.Designer.Repository.ORMImplementation.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Altinn.Studio.Designer.Repository.ORMImplementation.Data.EntityConfigurations;

/// <summary>
/// Maps <see cref="PublishedAppsCountDbModel"/> to the table designer.published_apps_counts.
/// </summary>
public sealed class PublishedAppsCountConfiguration : IEntityTypeConfiguration<PublishedAppsCountDbModel>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<PublishedAppsCountDbModel> builder)
    {
        builder.ToTable("published_apps_counts", "designer");

        builder
            .HasKey(e => new
            {
                e.Environment,
                e.CountedOn,
                e.Org,
            })
            .HasName("published_apps_counts_pkey");

        builder.Property(e => e.Org).HasColumnType("character varying").HasColumnName("org").IsRequired();

        builder
            .Property(e => e.Environment)
            .HasColumnType("character varying")
            .HasColumnName("environment")
            .IsRequired();

        builder.Property(e => e.CountedOn).HasColumnType("date").HasColumnName("counted_on").IsRequired();

        builder.Property(e => e.CountedAt).HasColumnType("timestamptz").HasColumnName("counted_at").IsRequired();

        builder.Property(e => e.AppCount).HasColumnType("integer").HasColumnName("app_count").IsRequired();

        builder.Property(e => e.AddedCount).HasColumnType("integer").HasColumnName("added_count").IsRequired();

        builder.Property(e => e.RemovedCount).HasColumnType("integer").HasColumnName("removed_count").IsRequired();

        builder.Property(e => e.Apps).HasColumnType("character varying[]").HasColumnName("apps").IsRequired();
    }
}
