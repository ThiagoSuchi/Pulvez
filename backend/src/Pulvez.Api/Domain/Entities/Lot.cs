namespace Pulvez.Api.Domain.Entities;

public sealed class Lot
{
    public int Id { get; set; }
    public int OperationId { get; set; }
    public int? ZoneId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? BoundaryGeoJson { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }

    public Operation Operation { get; set; } = null!;
    public Zone? Zone { get; set; }
    public ICollection<Image> LegacyImages { get; } = new List<Image>();
    public ICollection<LotImageSelection> ImageSelections { get; } = new List<LotImageSelection>();
}
