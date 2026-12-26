namespace Pulvez.Api.Domain.Entities;

public sealed class Zone
{
    public int Id { get; set; }
    public int OperationId { get; set; }
    public string Name { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public Operation Operation { get; set; } = null!;
    public ICollection<Image> Images { get; } = new List<Image>();
    public ICollection<Lot> Lots { get; } = new List<Lot>();
}
