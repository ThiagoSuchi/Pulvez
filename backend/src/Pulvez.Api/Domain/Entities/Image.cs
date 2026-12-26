namespace Pulvez.Api.Domain.Entities;

public sealed class Image
{
    public int Id { get; set; }
    public int OperationId { get; set; }
    public int? ZoneId { get; set; }
    public int? LegacyLotId { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public long FileSize { get; set; }
    public DateTime? CapturedAt { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public DateTime ImportedAt { get; set; } = DateTime.UtcNow;
    public MetadataStatus MetadataStatus { get; set; } = MetadataStatus.Pending;

    public Operation Operation { get; set; } = null!;
    public Zone? Zone { get; set; }
    public Lot? LegacyLot { get; set; }
    public ICollection<LotImageSelection> LotSelections { get; } = new List<LotImageSelection>();
}
