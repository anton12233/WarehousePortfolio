namespace WarehousePortfolio.Data;

public sealed class IdempotencyRecord
{
    public int Id { get; set; }

    public string Subject { get; set; } = null!;

    public string IdempotencyKey { get; set; } = null!;

    public string RequestHash { get; set; } = null!;

    public string ResponseBody { get; set; } = null!;

    public DateTimeOffset CreatedAt { get; set; }
}
