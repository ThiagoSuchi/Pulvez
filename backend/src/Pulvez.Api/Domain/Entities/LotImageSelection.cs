namespace Pulvez.Api.Domain.Entities;

public sealed class LotImageSelection
{
    public int LotId { get; set; }
    public int ImageId { get; set; }
    public int OperationId { get; set; }
    public int ZoneId { get; set; }
    public LotImageSelectionState State { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public Lot Lot { get; set; } = null!;
    public Image Image { get; set; } = null!;
    public Zone Zone { get; set; } = null!;
}
