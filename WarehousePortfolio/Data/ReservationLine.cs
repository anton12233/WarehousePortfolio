namespace WarehousePortfolio.Data;

public sealed class ReservationLine
{
    public int Id { get; set; }

    public int ReservationId { get; set; }

    public Reservation Reservation { get; set; } = null!;

    public string Sku { get; set; } = null!;

    public int Quantity { get; set; }
}
