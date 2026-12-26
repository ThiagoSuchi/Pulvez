using System.Text.Json;

namespace Pulvez.Api.Contracts.Lots;

public sealed record GeoJsonPolygonDto(string? Type, JsonElement Coordinates);
