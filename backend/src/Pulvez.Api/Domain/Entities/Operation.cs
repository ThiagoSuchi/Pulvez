namespace Pulvez.Api.Domain.Entities;

public sealed class Operation
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<Zone> Zones { get; } = new List<Zone>();
    public ICollection<Lot> Lots { get; } = new List<Lot>();
    public ICollection<Image> Images { get; } = new List<Image>();
}
