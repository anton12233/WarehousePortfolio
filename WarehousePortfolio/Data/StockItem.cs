namespace WarehousePortfolio.Data;

public sealed class StockItem
{
    public int Id { get; set; }

    public int WarehouseId { get; set; }

    public Warehouse Warehouse { get; set; } = null!;

    public string Sku { get; set; } = null!;

    public int OnHand { get; set; }

    public int Reserved { get; set; }
}
