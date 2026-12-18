using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace BorsaTahmin.Data.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DailySentiments",
                columns: table => new
                {
                    Symbol = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    TradingDay = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    Score = table.Column<double>(type: "REAL", nullable: false),
                    NewsCount = table.Column<int>(type: "INTEGER", nullable: false),
                    Ema3 = table.Column<double>(type: "REAL", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DailySentiments", x => new { x.Symbol, x.TradingDay });
                });

            migrationBuilder.CreateTable(
                name: "DataSourceStatuses",
                columns: table => new
                {
                    Source = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    LastSuccessAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastError = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    RecordCount = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DataSourceStatuses", x => x.Source);
                });

            migrationBuilder.CreateTable(
                name: "News",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Symbol = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    PublishedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    TradingDay = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    Headline = table.Column<string>(type: "TEXT", maxLength: 600, nullable: false),
                    Source = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Url = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    ManualLabel = table.Column<int>(type: "INTEGER", nullable: true),
                    PredictedLabel = table.Column<int>(type: "INTEGER", nullable: true),
                    PPos = table.Column<float>(type: "REAL", nullable: true),
                    PNeg = table.Column<float>(type: "REAL", nullable: true),
                    PNeu = table.Column<float>(type: "REAL", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_News", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Predictions",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Symbol = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    ForDate = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    ModelName = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    Direction = table.Column<int>(type: "INTEGER", nullable: false),
                    Probability = table.Column<float>(type: "REAL", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ActualDirection = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Predictions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Prices",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Symbol = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    Date = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    Open = table.Column<decimal>(type: "TEXT", nullable: false),
                    High = table.Column<decimal>(type: "TEXT", nullable: false),
                    Low = table.Column<decimal>(type: "TEXT", nullable: false),
                    Close = table.Column<decimal>(type: "TEXT", nullable: false),
                    AdjClose = table.Column<decimal>(type: "TEXT", nullable: false),
                    Volume = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Prices", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Stocks",
                columns: table => new
                {
                    Symbol = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    IsIndex = table.Column<bool>(type: "INTEGER", nullable: false),
                    Aliases = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Stocks", x => x.Symbol);
                });

            migrationBuilder.InsertData(
                table: "Stocks",
                columns: new[] { "Symbol", "Aliases", "IsIndex", "Name" },
                values: new object[,]
                {
                    { "AKBNK", "Akbank", false, "Akbank" },
                    { "ASELS", "Aselsan", false, "Aselsan" },
                    { "BIMAS", "BİM", false, "BİM Birleşik Mağazalar" },
                    { "GARAN", "Garanti", false, "Garanti BBVA" },
                    { "THYAO", "THY;Türk Hava Yolları;Türk Hava", false, "Türk Hava Yolları" },
                    { "XU100", "BIST;Borsa İstanbul;endeks", true, "BIST 100" }
                });

            migrationBuilder.CreateIndex(
                name: "IX_News_Symbol_TradingDay",
                table: "News",
                columns: new[] { "Symbol", "TradingDay" });

            migrationBuilder.CreateIndex(
                name: "IX_News_Url",
                table: "News",
                column: "Url",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Predictions_Symbol_ForDate_ModelName",
                table: "Predictions",
                columns: new[] { "Symbol", "ForDate", "ModelName" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Prices_Symbol_Date",
                table: "Prices",
                columns: new[] { "Symbol", "Date" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DailySentiments");

            migrationBuilder.DropTable(
                name: "DataSourceStatuses");

            migrationBuilder.DropTable(
                name: "News");

            migrationBuilder.DropTable(
                name: "Predictions");

            migrationBuilder.DropTable(
                name: "Prices");

            migrationBuilder.DropTable(
                name: "Stocks");
        }
    }
}
