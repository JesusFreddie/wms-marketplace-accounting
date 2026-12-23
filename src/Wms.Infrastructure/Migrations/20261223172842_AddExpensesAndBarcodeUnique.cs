using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wms.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddExpensesAndBarcodeUnique : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Products_Barcode",
                table: "Products");

            migrationBuilder.AddColumn<decimal>(
                name: "CommissionAmount",
                table: "Sales",
                type: "TEXT",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ExternalOrderId",
                table: "Sales",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "LogisticsAmount",
                table: "Sales",
                type: "TEXT",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Marketplace",
                table: "Sales",
                type: "TEXT",
                maxLength: 24,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ExpenseKinds",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Code = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    IsVariable = table.Column<bool>(type: "INTEGER", nullable: false),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExpenseKinds", x => x.Id);
                });

            migrationBuilder.InsertData(
                table: "ExpenseKinds",
                columns: new[] { "Id", "Code", "Name", "IsVariable", "SortOrder" },
                values: new object[,]
                {
                    { 1, "Commission", "Комиссия площадки", true, 10 },
                    { 2, "Logistics", "Логистика и доставка", true, 20 },
                    { 3, "LastMile", "Последняя миля", true, 30 },
                    { 4, "Acquiring", "Эквайринг", true, 40 },
                    { 5, "Storage", "Хранение", false, 50 },
                    { 6, "Advertising", "Реклама и продвижение", false, 60 },
                    { 7, "Penalty", "Штрафы и удержания", false, 70 },
                    { 8, "Other", "Прочие", false, 80 }
                });

            migrationBuilder.CreateTable(
                name: "ExpenseEntries",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ExpenseKindId = table.Column<int>(type: "INTEGER", nullable: false),
                    ExpenseDate = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    Amount = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: false),
                    VatAmount = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: true),
                    Currency = table.Column<string>(type: "TEXT", maxLength: 8, nullable: false),
                    Marketplace = table.Column<string>(type: "TEXT", maxLength: 24, nullable: true),
                    SaleId = table.Column<int>(type: "INTEGER", nullable: true),
                    SaleLineId = table.Column<int>(type: "INTEGER", nullable: true),
                    ProductId = table.Column<int>(type: "INTEGER", nullable: true),
                    WarehouseId = table.Column<int>(type: "INTEGER", nullable: true),
                    Period = table.Column<string>(type: "TEXT", maxLength: 7, nullable: false),
                    Source = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    ExternalKey = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    Comment = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    DocumentNumber = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    Status = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    PostedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    ReversalOfEntryId = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExpenseEntries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExpenseEntries_ExpenseEntries_ReversalOfEntryId",
                        column: x => x.ReversalOfEntryId,
                        principalTable: "ExpenseEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExpenseEntries_ExpenseKinds_ExpenseKindId",
                        column: x => x.ExpenseKindId,
                        principalTable: "ExpenseKinds",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExpenseEntries_Products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "Products",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExpenseEntries_SaleLines_SaleLineId",
                        column: x => x.SaleLineId,
                        principalTable: "SaleLines",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExpenseEntries_Sales_SaleId",
                        column: x => x.SaleId,
                        principalTable: "Sales",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExpenseEntries_Warehouses_WarehouseId",
                        column: x => x.WarehouseId,
                        principalTable: "Warehouses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            // Перед уникальным индексом разводим уже существующие дубли штрихкодов:
            // первая позиция сохраняет штрихкод, дубли получают новый уникальный 13-значный код.
            migrationBuilder.Sql(
                """
                UPDATE Products
                SET Barcode = '4600009' || printf('%06d', Id)
                WHERE Barcode IS NOT NULL
                  AND Id NOT IN (SELECT MIN(Id) FROM Products WHERE Barcode IS NOT NULL GROUP BY Barcode);
                """);

            migrationBuilder.CreateIndex(
                name: "IX_Products_Barcode",
                table: "Products",
                column: "Barcode",
                unique: true,
                filter: "\"Barcode\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseEntries_ExpenseDate",
                table: "ExpenseEntries",
                column: "ExpenseDate");

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseEntries_ExpenseKindId",
                table: "ExpenseEntries",
                column: "ExpenseKindId");

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseEntries_ExternalKey_Marketplace",
                table: "ExpenseEntries",
                columns: new[] { "ExternalKey", "Marketplace" },
                unique: true,
                filter: "\"ExternalKey\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseEntries_Marketplace",
                table: "ExpenseEntries",
                column: "Marketplace");

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseEntries_Period",
                table: "ExpenseEntries",
                column: "Period");

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseEntries_ProductId",
                table: "ExpenseEntries",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseEntries_ReversalOfEntryId",
                table: "ExpenseEntries",
                column: "ReversalOfEntryId");

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseEntries_SaleId",
                table: "ExpenseEntries",
                column: "SaleId");

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseEntries_SaleLineId",
                table: "ExpenseEntries",
                column: "SaleLineId");

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseEntries_WarehouseId",
                table: "ExpenseEntries",
                column: "WarehouseId");

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseKinds_Code",
                table: "ExpenseKinds",
                column: "Code",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ExpenseEntries");

            migrationBuilder.DropTable(
                name: "ExpenseKinds");

            migrationBuilder.DropIndex(
                name: "IX_Products_Barcode",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "CommissionAmount",
                table: "Sales");

            migrationBuilder.DropColumn(
                name: "ExternalOrderId",
                table: "Sales");

            migrationBuilder.DropColumn(
                name: "LogisticsAmount",
                table: "Sales");

            migrationBuilder.DropColumn(
                name: "Marketplace",
                table: "Sales");

            migrationBuilder.CreateIndex(
                name: "IX_Products_Barcode",
                table: "Products",
                column: "Barcode");
        }
    }
}
