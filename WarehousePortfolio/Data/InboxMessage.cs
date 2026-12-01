namespace WarehousePortfolio.Data;

public sealed class InboxMessage
{
    public int MessageId { get; set; }

    public string Type { get; set; } = null!;

    public DateTimeOffset ProcessedAt { get; set; }
}
