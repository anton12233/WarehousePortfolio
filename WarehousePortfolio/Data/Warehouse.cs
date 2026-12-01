namespace WarehousePortfolio.Data;

public sealed class Warehouse
{
    public int Id { get; set; }

    public string Code { get; set; } = null!;

    public ICollection<StockItem> StockItems { get; set; } = new List<StockItem>();

    public ICollection<Reservation> Reservations { get; set; } = new List<Reservation>();
}
