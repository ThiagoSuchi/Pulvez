using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pulvez.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Stage5LotsAndImageSelections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Lots_OperationId",
                table: "Lots");

            migrationBuilder.AddColumn<string>(
                name: "BoundaryGeoJson",
                table: "Lots",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "DeletedAt",
                table: "Lots",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsDeleted",
                table: "Lots",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "ZoneId",
                table: "Lots",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "AK_Images_Id_OperationId",
                table: "Images",
                columns: new[] { "Id", "OperationId" },
                unique: true);

            migrationBuilder.CreateTable(
                name: "LotImageSelections",
                columns: table => new
                {
                    LotId = table.Column<int>(type: "INTEGER", nullable: false),
                    ImageId = table.Column<int>(type: "INTEGER", nullable: false),
                    OperationId = table.Column<int>(type: "INTEGER", nullable: false),
                    ZoneId = table.Column<int>(type: "INTEGER", nullable: false),
                    State = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LotImageSelections", x => new { x.LotId, x.ImageId });
                    table.ForeignKey(
                        name: "FK_LotImageSelections_Images_ImageId_OperationId",
                        columns: x => new { x.ImageId, x.OperationId },
                        principalTable: "Images",
                        principalColumns: new[] { "Id", "OperationId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LotImageSelections_Lots_LotId_OperationId",
                        columns: x => new { x.LotId, x.OperationId },
                        principalTable: "Lots",
                        principalColumns: new[] { "Id", "OperationId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LotImageSelections_Zones_ZoneId_OperationId",
                        columns: x => new { x.ZoneId, x.OperationId },
                        principalTable: "Zones",
                        principalColumns: new[] { "Id", "OperationId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Lots_OperationId_IsDeleted",
                table: "Lots",
                columns: new[] { "OperationId", "IsDeleted" });

            migrationBuilder.CreateIndex(
                name: "IX_Lots_ZoneId_OperationId",
                table: "Lots",
                columns: new[] { "ZoneId", "OperationId" });

            migrationBuilder.CreateIndex(
                name: "IX_LotImageSelections_ImageId_OperationId",
                table: "LotImageSelections",
                columns: new[] { "ImageId", "OperationId" });

            migrationBuilder.CreateIndex(
                name: "IX_LotImageSelections_ImageId_State_LotId",
                table: "LotImageSelections",
                columns: new[] { "ImageId", "State", "LotId" });

            migrationBuilder.CreateIndex(
                name: "IX_LotImageSelections_LotId_OperationId",
                table: "LotImageSelections",
                columns: new[] { "LotId", "OperationId" });

            migrationBuilder.CreateIndex(
                name: "IX_LotImageSelections_LotId_State_ImageId",
                table: "LotImageSelections",
                columns: new[] { "LotId", "State", "ImageId" });

            migrationBuilder.CreateIndex(
                name: "IX_LotImageSelections_ZoneId_OperationId",
                table: "LotImageSelections",
                columns: new[] { "ZoneId", "OperationId" });

            migrationBuilder.Sql(
                """
                INSERT OR IGNORE INTO LotImageSelections
                    (LotId, ImageId, OperationId, ZoneId, State, UpdatedAt)
                SELECT
                    lot.Id,
                    image.Id,
                    image.OperationId,
                    image.ZoneId,
                    'ManualIncluded',
                    strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
                FROM Images image
                JOIN Lots lot
                  ON lot.Id = image.LotId
                 AND lot.OperationId = image.OperationId
                WHERE image.LotId IS NOT NULL
                  AND image.ZoneId IS NOT NULL
                  AND lot.ZoneId IS NOT NULL
                  AND image.ZoneId = lot.ZoneId;
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_Lots_Zones_ZoneId_OperationId",
                table: "Lots",
                columns: new[] { "ZoneId", "OperationId" },
                principalTable: "Zones",
                principalColumns: new[] { "Id", "OperationId" },
                onDelete: ReferentialAction.Restrict);

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Lots_Zones_ZoneId_OperationId",
                table: "Lots");

            migrationBuilder.DropTable(
                name: "LotImageSelections");

            migrationBuilder.DropIndex(
                name: "IX_Lots_OperationId_IsDeleted",
                table: "Lots");

            migrationBuilder.DropIndex(
                name: "IX_Lots_ZoneId_OperationId",
                table: "Lots");

            migrationBuilder.DropIndex(
                name: "AK_Images_Id_OperationId",
                table: "Images");

            migrationBuilder.DropColumn(
                name: "BoundaryGeoJson",
                table: "Lots");

            migrationBuilder.DropColumn(
                name: "DeletedAt",
                table: "Lots");

            migrationBuilder.DropColumn(
                name: "IsDeleted",
                table: "Lots");

            migrationBuilder.DropColumn(
                name: "ZoneId",
                table: "Lots");

            migrationBuilder.CreateIndex(
                name: "IX_Lots_OperationId",
                table: "Lots",
                column: "OperationId");
        }
    }
}
