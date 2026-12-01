using Microsoft.EntityFrameworkCore;

namespace WarehousePortfolio.Data;

public sealed class StockholdDbContext : DbContext
{
    public StockholdDbContext(DbContextOptions<StockholdDbContext> options)
        : base(options)
    {
    }

    public DbSet<Warehouse> Warehouses => Set<Warehouse>();

    public DbSet<StockItem> StockItems => Set<StockItem>();

    public DbSet<Reservation> Reservations => Set<Reservation>();

    public DbSet<ReservationLine> ReservationLines => Set<ReservationLine>();

    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();

    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    public DbSet<InboxMessage> InboxMessages => Set<InboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Warehouse>(entity =>
        {
            entity.ToTable("warehouses");
            entity.HasKey(e => e.Id).HasName("pk_warehouses");
            entity.Property(e => e.Id).HasColumnName("id").UseIdentityByDefaultColumn();
            entity.Property(e => e.Code).HasColumnName("code").HasColumnType("text").IsRequired();
            entity.HasIndex(e => e.Code).IsUnique().HasDatabaseName("ux_warehouses_code");
            entity.HasData(new Warehouse { Id = 1, Code = "MAIN" });
        });

        modelBuilder.Entity<StockItem>(entity =>
        {
            entity.ToTable("stock_items", table =>
            {
                table.HasCheckConstraint("ck_stock_items_on_hand_non_negative", "on_hand >= 0");
                table.HasCheckConstraint("ck_stock_items_reserved_non_negative", "reserved >= 0");
                table.HasCheckConstraint("ck_stock_items_reserved_lte_on_hand", "reserved <= on_hand");
            });
            entity.HasKey(e => e.Id).HasName("pk_stock_items");
            entity.Property(e => e.Id).HasColumnName("id").UseIdentityByDefaultColumn();
            entity.Property(e => e.WarehouseId).HasColumnName("warehouse_id");
            entity.Property(e => e.Sku).HasColumnName("sku").HasColumnType("text").IsRequired();
            entity.Property(e => e.OnHand).HasColumnName("on_hand");
            entity.Property(e => e.Reserved).HasColumnName("reserved");
            entity.HasIndex(e => new { e.WarehouseId, e.Sku })
                .IsUnique()
                .HasDatabaseName("ux_stock_items_warehouse_id_sku");
            entity.HasOne(e => e.Warehouse)
                .WithMany(e => e.StockItems)
                .HasForeignKey(e => e.WarehouseId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("fk_stock_items_warehouse_id");
        });

        modelBuilder.Entity<Reservation>(entity =>
        {
            entity.ToTable("reservations", table =>
            {
                table.HasCheckConstraint(
                    "ck_reservations_status",
                    "status IN ('pending', 'confirmed', 'released', 'expired')");
            });
            entity.HasKey(e => e.Id).HasName("pk_reservations");
            entity.Property(e => e.Id).HasColumnName("id").UseIdentityByDefaultColumn();
            entity.Property(e => e.WarehouseId).HasColumnName("warehouse_id");
            entity.Property(e => e.Status)
                .HasColumnName("status")
                .HasColumnType("text")
                .HasConversion(
                    value => ToStatus(value),
                    value => FromStatus(value))
                .IsRequired();
            entity.Property(e => e.ExpiresAt).HasColumnName("expires_at").HasColumnType("timestamptz");
            entity.Property(e => e.Subject).HasColumnName("subject").HasColumnType("text").IsRequired();
            entity.Property(e => e.IdempotencyKey).HasColumnName("idempotency_key").HasColumnType("text").IsRequired();
            entity.Property(e => e.RequestHash).HasColumnName("request_hash").HasColumnType("text").IsRequired();
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
            entity.HasIndex(e => new { e.Subject, e.IdempotencyKey })
                .IsUnique()
                .HasDatabaseName("ux_reservations_subject_idempotency_key");
            entity.HasIndex(e => e.WarehouseId).HasDatabaseName("ix_reservations_warehouse_id");
            entity.HasIndex(e => new { e.Status, e.ExpiresAt, e.Id })
                .HasDatabaseName("ix_reservations_pending_expires_at")
                .HasFilter("status = 'pending'");
            entity.HasOne(e => e.Warehouse)
                .WithMany(e => e.Reservations)
                .HasForeignKey(e => e.WarehouseId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("fk_reservations_warehouse_id");
        });

        modelBuilder.Entity<ReservationLine>(entity =>
        {
            entity.ToTable("reservation_lines", table =>
            {
                table.HasCheckConstraint("ck_reservation_lines_quantity_positive", "quantity >= 1");
            });
            entity.HasKey(e => e.Id).HasName("pk_reservation_lines");
            entity.Property(e => e.Id).HasColumnName("id").UseIdentityByDefaultColumn();
            entity.Property(e => e.ReservationId).HasColumnName("reservation_id");
            entity.Property(e => e.Sku).HasColumnName("sku").HasColumnType("text").IsRequired();
            entity.Property(e => e.Quantity).HasColumnName("quantity");
            entity.HasIndex(e => new { e.ReservationId, e.Sku })
                .IsUnique()
                .HasDatabaseName("ux_reservation_lines_reservation_id_sku");
            entity.HasOne(e => e.Reservation)
                .WithMany(e => e.Lines)
                .HasForeignKey(e => e.ReservationId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("fk_reservation_lines_reservation_id");
        });

        modelBuilder.Entity<IdempotencyRecord>(entity =>
        {
            entity.ToTable("idempotency_records");
            entity.HasKey(e => e.Id).HasName("pk_idempotency_records");
            entity.Property(e => e.Id).HasColumnName("id").UseIdentityByDefaultColumn();
            entity.Property(e => e.Subject).HasColumnName("subject").HasColumnType("text").IsRequired();
            entity.Property(e => e.IdempotencyKey).HasColumnName("idempotency_key").HasColumnType("text").IsRequired();
            entity.Property(e => e.RequestHash).HasColumnName("request_hash").HasColumnType("text").IsRequired();
            entity.Property(e => e.ResponseBody).HasColumnName("response_body").HasColumnType("jsonb").IsRequired();
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            entity.HasIndex(e => new { e.Subject, e.IdempotencyKey })
                .IsUnique()
                .HasDatabaseName("ux_idempotency_records_subject_idempotency_key");
        });

        modelBuilder.Entity<OutboxMessage>(entity =>
        {
            entity.ToTable("outbox_messages");
            entity.HasKey(e => e.Id).HasName("pk_outbox_messages");
            entity.Property(e => e.Id).HasColumnName("id").UseIdentityByDefaultColumn();
            entity.Property(e => e.Type).HasColumnName("type").HasColumnType("text").IsRequired();
            entity.Property(e => e.Payload).HasColumnName("payload").HasColumnType("jsonb").IsRequired();
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            entity.Property(e => e.PublishedAt).HasColumnName("published_at").HasColumnType("timestamptz");
            entity.Property(e => e.Attempts).HasColumnName("attempts").HasDefaultValue(0);
            entity.Property(e => e.FailedAt).HasColumnName("failed_at").HasColumnType("timestamptz");
            entity.HasIndex(e => new { e.CreatedAt, e.Id })
                .HasDatabaseName("ix_outbox_messages_unpublished")
                .HasFilter("published_at IS NULL AND failed_at IS NULL");
        });

        modelBuilder.Entity<InboxMessage>(entity =>
        {
            entity.ToTable("inbox_messages");
            entity.HasKey(e => e.MessageId).HasName("pk_inbox_messages");
            // Значение совпадает с outbox_messages.id, его задаёт приложение.
            entity.Property(e => e.MessageId).HasColumnName("message_id").ValueGeneratedNever();
            entity.Property(e => e.Type).HasColumnName("type").HasColumnType("text").IsRequired();
            entity.Property(e => e.ProcessedAt).HasColumnName("processed_at").HasColumnType("timestamptz");
        });
    }

    private static string ToStatus(ReservationStatus status) => status switch
    {
        ReservationStatus.Pending => "pending",
        ReservationStatus.Confirmed => "confirmed",
        ReservationStatus.Released => "released",
        ReservationStatus.Expired => "expired",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null)
    };

    private static ReservationStatus FromStatus(string status) => status switch
    {
        "pending" => ReservationStatus.Pending,
        "confirmed" => ReservationStatus.Confirmed,
        "released" => ReservationStatus.Released,
        "expired" => ReservationStatus.Expired,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null)
    };
}
