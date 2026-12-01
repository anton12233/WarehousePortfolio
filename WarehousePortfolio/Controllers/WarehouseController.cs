using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using WarehousePortfolio.Data;

namespace WarehousePortfolio.Controllers;

[ApiController]
[Route("[controller]")]
public class WarehouseController(StockholdDbContext db) : ControllerBase
{
    [HttpGet(Name = "GetWarehouse")]
    public async Task<ActionResult<IReadOnlyList<WarehouseStockResponse>>> Get()
    {
        List<WarehouseStockResponse> warehouse = await db.Warehouses.AsNoTracking()
            .Select(w => new WarehouseStockResponse(
                w.Id,
                w.Code,
                w.StockItems.Select(s => new StockItemResponse(
                    s.Sku,
                    s.OnHand,
                    s.Reserved,
                    s.OnHand - s.Reserved
                )).ToList()
            ))
            .ToListAsync();
        return Ok(warehouse);
    }
}


public sealed record WarehouseStockResponse(
    int Id,
    string Code,
    IReadOnlyList<StockItemResponse> Stock);
public sealed record StockItemResponse(
    string Sku,
    int OnHand,
    int Reserved,
    int Available);