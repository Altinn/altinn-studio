using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;
using WorkflowEngine.Data.Constants;
using WorkflowEngine.Data.Conventions;
using WorkflowEngine.Data.Entities;
using WorkflowEngine.Models;

namespace WorkflowEngine.Data.Context;

internal sealed class EngineDbContext : DbContext
{
    public EngineDbContext(DbContextOptions<EngineDbContext> options)
        : base(options) { }

    public DbSet<WorkflowEntity> Workflows { get; set; }
    public DbSet<StepEntity> Steps { get; set; }
    public DbSet<IdempotencyKeyEntity> IdempotencyKeys { get; set; }

    /// <summary>
    /// Gets or sets the workflow collection entities stored in the database.
    /// </summary>
    public DbSet<WorkflowCollectionEntity> WorkflowCollections { get; set; }

    public DbSet<MailboxEntity> Mailboxes { get; set; }

    public DbSet<MailboxDeliveryEntity> MailboxDeliveries { get; set; }

    public DbSet<MailboxReceiverEntity> MailboxReceivers { get; set; }

    /// <summary>
    /// Gets or sets the per-namespace circuit breaker state rows for failure-storm throttling.
    /// </summary>
    public DbSet<NamespaceThrottleEntity> NamespaceThrottles { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.HasDefaultSchema(SchemaNames.Engine);

        // Configure Workflow entity
        modelBuilder.Entity<WorkflowEntity>(entity =>
        {
            // Indexes
            entity.HasIndex(e => e.Status);
            entity.HasIndex(e => e.CreatedAt);
            // Backs the per-collection rollup behind the collections health view
            // (GetCollectionWorkflowCounts). Namespace is in the key because a collection key is
            // unique per namespace, not globally; status and is_head ride along so the grouped
            // COUNT(*) FILTER never leaves the index. Supersedes the bare collection_key index —
            // a leading-column prefix serves every lookup that one did.
            entity
                .HasIndex(e => new { e.CollectionKey, e.Namespace })
                .IncludeProperties(e => new { e.Status, e.IsHead });

            entity.HasIndex(e => new { e.Namespace, e.Status });

            // Backs the collections discovery scan (?failures=), which is driven
            // workflows → collections: only failed rows are indexed, so the scan is proportional
            // to the failures rather than to the namespace. is_head rides along for the
            // primary/auxiliary facet. Same constancy contract as the other partial indexes —
            // the filter interpolates the status set the query itself uses.
            entity
                .HasIndex(e => new { e.Namespace, e.CollectionKey }, "ix_workflows_namespace_collection_key_failed")
                .HasFilter($"status IN ({PersistentItemStatusMap.FailedSqlList})")
                .IncludeProperties(e => e.IsHead);

            // Backs the throttle sweep's per-namespace GROUP BY counts over incomplete
            // workflows, reading no column the index does not carry. Deliberately narrow:
            // (namespace, status) repeats across every row of a namespace, so btree
            // deduplication keeps this index a fraction of the size a unique trailing key
            // would make it. Same constancy contract as the retention index below.
            entity
                .HasIndex(e => new { e.Namespace, e.Status }, "ix_workflows_namespace_status_incomplete")
                .HasFilter($"status IN ({PersistentItemStatusMap.IncompleteSqlList})");

            // See EngineRepository.IncompleteAndFailedWorkflowCountsSql.
            entity
                .HasIndex(e => new { e.Namespace, e.Status }, "ix_workflows_namespace_status_failed")
                .HasFilter($"status IN ({PersistentItemStatusMap.FailedSqlList})");

            // Backs the throttle sweep's park pass, which walks one namespace's Requeued
            // population in keyset pages ordered by id. id has to be a key column for the page
            // boundary to narrow the scan instead of filtering it afterwards; without this index
            // the planner drives the walk off the primary key and re-reads every row the earlier
            // pages already walked, once per page. throttled_until rides along as an INCLUDE
            // column, for the fetch-gate index's reason below: it is the residual filter that
            // rejects the already-parked majority, so carrying it here answers a whole page from
            // the index rather than a heap visit per candidate. Kept separate from the counts
            // index rather than folded into it as a third key column — that would cost the counts
            // index its deduplication, and this index only has to cover Requeued rows, a small
            // population outside a storm.
            entity
                .HasIndex(e => new { e.Namespace, e.Id }, "ix_workflows_namespace_id_requeued")
                .HasFilter($"status = {PersistentItemStatusMap.RequeuedSqlLiteral}")
                .IncludeProperties(e => e.ThrottledUntil);

            // Backs the fetch gate; the shared constant keeps it aligned with every other reader.
            // throttled_until rides along as an INCLUDE column (not a key): it is only ever a
            // residual filter — never an ordering or range key — so keeping it out of the btree key
            // preserves today's key shape and comparison costs while making the column available
            // to index-only reads.
            entity
                .HasIndex(e => new { e.BackoffUntil, e.CreatedAt })
                .HasFilter($"status IN ({PersistentItemStatusMap.FetchableSqlList})")
                .HasNullSortOrder(NullSortOrder.NullsFirst, NullSortOrder.NullsLast)
                .IncludeProperties(e => e.ThrottledUntil);

            entity.HasIndex(e => e.HeartbeatAt).HasFilter($"status = {(int)PersistentItemStatus.Processing}");

            // Backs the retention candidate scan (DbMaintenanceService). Using the same constant
            // keeps it aligned with the terminal-status lists interpolated into that SQL —
            // if the sets diverge, Postgres can no longer use this partial index.
            entity.HasIndex(e => e.UpdatedAt).HasFilter($"status IN ({PersistentItemStatusMap.FinishedSqlList})");

            // Backs the completed state sweep (DbMaintenanceService). A cleared workflow leaves the index, so
            // the sweep reads only what it still has to clear, not every completed workflow retention keeps.
            // Same constancy contract as the retention index above. Named, because EF keys an unnamed index
            // by its property set, which the retention index already holds.
            entity
                .HasIndex(e => e.UpdatedAt, "ix_workflows_updated_at_completed_state")
                .HasFilter($"status IN ({PersistentItemStatusMap.SuccessfulSqlList}) AND state_cleared_at IS NULL");
            entity.HasIndex(e => e.Labels).HasMethod("gin");
            entity
                .Property(e => e.Labels)
                .HasConversion(
                    JsonbConverter<Dictionary<string, string>>.Converter,
                    JsonbConverter<Dictionary<string, string>>.Comparer
                );

            // Self-referencing many-to-many: a workflow can depend on many other workflows.
            // Dependents is the inverse navigation — workflows that declare this one as a dependency.
            // The join table schema is unchanged; EF resolves Dependencies vs Dependents from the FK columns.
            entity
                .HasMany(e => e.Dependencies)
                .WithMany(e => e.Dependents)
                .UsingEntity(
                    "workflow_dependency",
                    l => l.HasOne(typeof(WorkflowEntity)).WithMany().HasForeignKey("DependsOnWorkflowId"),
                    r => r.HasOne(typeof(WorkflowEntity)).WithMany().HasForeignKey("WorkflowId"),
                    j =>
                    {
                        j.HasKey("WorkflowId", "DependsOnWorkflowId");
                        j.HasIndex("DependsOnWorkflowId");
                    }
                );

            // Self-referencing many-to-many: optional links to related workflows
            entity
                .HasMany(e => e.Links)
                .WithMany()
                .UsingEntity(
                    "workflow_link",
                    l => l.HasOne(typeof(WorkflowEntity)).WithMany().HasForeignKey("LinkedWorkflowId"),
                    r => r.HasOne(typeof(WorkflowEntity)).WithMany().HasForeignKey("WorkflowId"),
                    j =>
                    {
                        j.HasKey("WorkflowId", "LinkedWorkflowId");
                        j.HasIndex("LinkedWorkflowId");
                    }
                );
        });

        // Configure Step entity
        modelBuilder.Entity<StepEntity>(entity =>
        {
            entity.HasIndex(e => new { e.JobId, e.Status });
            entity.HasIndex(e => e.Labels).HasMethod("gin");
            entity
                .Property(e => e.Labels)
                .HasConversion(
                    JsonbConverter<Dictionary<string, string>>.Converter,
                    JsonbConverter<Dictionary<string, string>>.Comparer
                );
            entity
                .Property(e => e.ErrorHistory)
                .HasConversion(JsonbConverter<List<ErrorEntry>>.Converter, JsonbConverter<List<ErrorEntry>>.Comparer);
        });

        // Configure IdempotencyKey entity
        modelBuilder.Entity<IdempotencyKeyEntity>(entity =>
        {
            entity.HasKey(e => new { e.IdempotencyKey, e.Namespace });
            entity.HasIndex(e => e.CreatedAt);
        });

        // Configure WorkflowCollection entity
        modelBuilder.Entity<WorkflowCollectionEntity>(entity =>
        {
            entity.HasKey(e => new { e.Key, e.Namespace });

            // Keyset pagination reads WHERE namespace = … AND key > cursor ORDER BY key. The
            // primary key leads with key, so it cannot serve namespace-equality and key-order
            // together; this composite does, and a leading-column prefix still serves every
            // namespace lookup the bare index did.
            entity.HasIndex(e => new { e.Namespace, e.Key });
        });

        // Configure NamespaceThrottle entity
        modelBuilder.Entity<NamespaceThrottleEntity>(entity =>
        {
            entity
                .Property(e => e.Canaries)
                .HasConversion(
                    JsonbConverter<List<ThrottleCanary>>.Converter,
                    JsonbConverter<List<ThrottleCanary>>.Comparer
                );
        });

        // Configure Mailbox entity
        modelBuilder.Entity<MailboxEntity>(entity =>
        {
            entity.HasKey(e => e.Id);

            // The mint's serialization point: two concurrent mints of the same key contend on this index.
            entity.HasIndex(e => new { e.Namespace, e.IdempotencyKey }).IsUnique();

            // One index for both questions: the mint's count of *open* mailboxes (a whole-key equality,
            // index-only) and the dashboard's status-agnostic read (which ignores the trailing `status`).

            // EF's lambda `HasIndex` keys the model's index by property set — a second call over the same
            // properties reconfigures the first, scaffolding as a RenameIndex that keeps the filter. Pinned by
            // MailboxDashboardTests.TheCollectionKeyIndex_CoversBothTheMintsCountAndTheDashboardsRead.
            entity
                .HasIndex(e => new
                {
                    e.Namespace,
                    e.CollectionKey,
                    e.Status,
                })
                .HasDatabaseName("ix_mailboxes_namespace_collection_key");

            // The deadline sweep's scan: partial on 'open', ordered by deadline, so a quiet tick reads one entry.
            entity
                .HasIndex(e => e.Deadline)
                .HasDatabaseName("ix_mailboxes_deadline_open")
                .HasFilter($"status = '{MailboxStatusMap.Open}'");

            // The retention purge's scan: partial on 'disposed', keyed by the instant it closed.
            entity
                .HasIndex(e => e.DisposedAt)
                .HasDatabaseName("ix_mailboxes_disposed_at")
                .HasFilter($"status = '{MailboxStatusMap.Disposed}'");

            entity.Property(e => e.NextIdx).HasDefaultValue(0L);
            entity.Property(e => e.NextSeq).HasDefaultValue(0L);

            entity
                .Property(e => e.Status)
                .HasColumnType("text")
                .HasConversion(v => MailboxStatusMap.ToDbValue(v), v => MailboxStatusMap.FromDbValue(v))
                .HasDefaultValue(MailboxStatus.Open);

            entity
                .Property(e => e.DisposedReason)
                .HasColumnType("text")
                .HasConversion(
                    v => v == null ? null : MailboxStatusMap.ToDbValue(v.Value),
                    v => v == null ? null : MailboxStatusMap.ReasonFromDbValue(v)
                );

            entity.ToTable(table =>
            {
                table.HasCheckConstraint(
                    "ck_mailboxes_status",
                    $"status IN ('{MailboxStatusMap.Open}', '{MailboxStatusMap.Disposed}')"
                );
                table.HasCheckConstraint(
                    "ck_mailboxes_disposed_reason",
                    $"disposed_reason IN ('{MailboxStatusMap.ReasonRequest}', '{MailboxStatusMap.ReasonDeadline}')"
                );

                // Disposal fields are set with the status or not at all, making "disposedReason is null exactly
                // while open" a schema property.
                table.HasCheckConstraint(
                    "ck_mailboxes_disposal_is_complete",
                    $"(status = '{MailboxStatusMap.Open}' AND disposed_reason IS NULL AND disposed_at IS NULL) "
                        + $"OR (status = '{MailboxStatusMap.Disposed}' AND disposed_reason IS NOT NULL AND disposed_at IS NOT NULL)"
                );
            });
        });

        // Configure MailboxDelivery entity
        modelBuilder.Entity<MailboxDeliveryEntity>(entity =>
        {
            // The position is the address the receiver reads its delivery by, so it is the primary key.
            entity.HasKey(e => new { e.MailboxId, e.Idx });

            // What makes a forwarder's resend idempotent — the schema's guarantee against a future writer that
            // appends without the mailbox row lock.
            entity.HasIndex(e => new { e.MailboxId, e.IdempotencyKey }).IsUnique();

            // No cascade: retention purges children first, so an accidental mailbox delete fails loudly.
            entity
                .HasOne<MailboxEntity>()
                .WithMany()
                .HasForeignKey(e => e.MailboxId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // Configure MailboxReceiver entity
        modelBuilder.Entity<MailboxReceiverEntity>(entity =>
        {
            // The wake's key: a delivery landing at a position asks who, if anyone, is waiting there.
            entity.HasKey(e => new { e.MailboxId, e.Seq });

            // The executor's key: one receive workflow consumes exactly one position, enforced by the schema.
            entity.HasIndex(e => e.WorkflowId).IsUnique();

            // No cascade, matching mailbox_deliveries.
            entity
                .HasOne<MailboxEntity>()
                .WithMany()
                .HasForeignKey(e => e.MailboxId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.ToTable(table =>
                // One of the two stamps is always set at insert: a row with neither would read as parked forever.
                table.HasCheckConstraint(
                    "ck_mailbox_receivers_enqueue_outcome_is_recorded",
                    "held_at IS NOT NULL OR released_at IS NOT NULL"
                )
            );
        });

        SnakeCaseNamingConvention.Apply(modelBuilder);
    }

    /// <summary>
    /// Generic EF Core value converter + comparer for <c>T? ↔ jsonb</c>.
    /// The converter is needed because our <see cref="SqlBulkInserter"/> uses COPY BINARY
    /// (Npgsql handles jsonb natively for normal EF queries). The comparer enables correct
    /// change tracking and silences EF warning 10620.
    /// </summary>
    private static class JsonbConverter<T>
        where T : class
    {
        // EF expression trees don't support throw expressions; value is never null (serialized by us)
#pragma warning disable NX0003
        public static readonly ValueConverter<T?, string> Converter = new(
            v => JsonSerializer.Serialize(v, JsonOptions.Default),
            v => JsonSerializer.Deserialize<T>(v, JsonOptions.Default)!
        );
#pragma warning restore NX0003

        public static readonly ValueComparer<T?> Comparer = new(
            equalsExpression: (a, b) => Serialize(a) == Serialize(b),
            hashCodeExpression: v => Serialize(v).GetHashCode(),
            snapshotExpression: v => v == null ? null : JsonSerializer.Deserialize<T>(Serialize(v), JsonOptions.Default)
        );

        private static string Serialize(T? value) => JsonSerializer.Serialize(value, JsonOptions.Default);
    }
}
