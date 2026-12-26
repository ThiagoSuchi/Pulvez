using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Pulvez.Api.Data;

#nullable disable

namespace Pulvez.Api.Data.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261225000100_LotImageSelectionGuards")]
public sealed class LotImageSelectionGuards : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            CREATE TRIGGER TR_LotImageSelections_SameZone_Insert
            BEFORE INSERT ON LotImageSelections
            WHEN NOT EXISTS (
                SELECT 1
                FROM Lots lot
                JOIN Images image ON image.Id = NEW.ImageId
                WHERE lot.Id = NEW.LotId
                  AND lot.OperationId = NEW.OperationId
                  AND lot.ZoneId = NEW.ZoneId
                  AND lot.IsDeleted = 0
                  AND image.OperationId = NEW.OperationId
                  AND image.ZoneId = NEW.ZoneId
            )
            BEGIN
                SELECT RAISE(ABORT, 'Lot and image must belong to the same active zone');
            END;
            """);
        migrationBuilder.Sql(
            """
            CREATE TRIGGER TR_LotImageSelections_SameZone_Update
            BEFORE UPDATE ON LotImageSelections
            WHEN NOT EXISTS (
                SELECT 1
                FROM Lots lot
                JOIN Images image ON image.Id = NEW.ImageId
                WHERE lot.Id = NEW.LotId
                  AND lot.OperationId = NEW.OperationId
                  AND lot.ZoneId = NEW.ZoneId
                  AND lot.IsDeleted = 0
                  AND image.OperationId = NEW.OperationId
                  AND image.ZoneId = NEW.ZoneId
            )
            BEGIN
                SELECT RAISE(ABORT, 'Lot and image must belong to the same active zone');
            END;
            """);
        migrationBuilder.Sql(
            """
            CREATE TRIGGER TR_Lots_ZoneChangeWithSelections
            BEFORE UPDATE OF ZoneId ON Lots
            WHEN NEW.ZoneId IS NOT OLD.ZoneId
              AND EXISTS (
                SELECT 1 FROM LotImageSelections selection
                WHERE selection.LotId = OLD.Id
                  AND selection.OperationId = OLD.OperationId
              )
            BEGIN
                SELECT RAISE(ABORT, 'Cannot change the zone of a lot with image selections');
            END;
            """);
        migrationBuilder.Sql(
            """
            CREATE TRIGGER TR_Images_ZoneChangeWithSelections
            BEFORE UPDATE OF ZoneId ON Images
            WHEN NEW.ZoneId IS NOT OLD.ZoneId
              AND EXISTS (
                SELECT 1 FROM LotImageSelections selection
                WHERE selection.ImageId = OLD.Id
                  AND selection.OperationId = OLD.OperationId
              )
            BEGIN
                SELECT RAISE(ABORT, 'Cannot change the zone of an image with lot selections');
            END;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP TRIGGER IF EXISTS TR_Images_ZoneChangeWithSelections;");
        migrationBuilder.Sql("DROP TRIGGER IF EXISTS TR_Lots_ZoneChangeWithSelections;");
        migrationBuilder.Sql("DROP TRIGGER IF EXISTS TR_LotImageSelections_SameZone_Update;");
        migrationBuilder.Sql("DROP TRIGGER IF EXISTS TR_LotImageSelections_SameZone_Insert;");
    }
}
