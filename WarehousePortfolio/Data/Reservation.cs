namespace WarehousePortfolio.Data;

public sealed class Reservation
{
    public int Id { get; set; }

    public int WarehouseId { get; set; }

    public Warehouse Warehouse { get; set; } = null!;

    public ReservationStatus Status { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public string Subject { get; set; } = null!;

    public string IdempotencyKey { get; set; } = null!;

    public string RequestHash { get; set; } = null!;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public ICollection<ReservationLine> Lines { get; set; } = new List<ReservationLine>();
}
