namespace WarehousePortfolio.Data;

public sealed class OutboxMessage
{
    public int Id { get; set; }

    public string Type { get; set; } = null!;

    public string Payload { get; set; } = null!;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? PublishedAt { get; set; }

    public int Attempts { get; set; }

    public DateTimeOffset? FailedAt { get; set; }
}
