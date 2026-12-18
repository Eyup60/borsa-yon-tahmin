using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace BorsaTahmin.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddMoreBistStocks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                INSERT OR IGNORE INTO "Stocks" ("Symbol", "Aliases", "IsIndex", "Name") VALUES
                    ('EREGL', 'Erdemir;Ereğli Demir Çelik;Ereğli', 0, 'Ereğli Demir Çelik'),
                    ('FROTO', 'Ford Otosan;Ford', 0, 'Ford Otosan'),
                    ('ISCTR', 'İş Bankası;Türkiye İş Bankası', 0, 'İş Bankası C'),
                    ('KCHOL', 'Koç Holding', 0, 'Koç Holding'),
                    ('PGSUS', 'Pegasus;Pegasus Hava', 0, 'Pegasus'),
                    ('SAHOL', 'Sabancı Holding;Sabancı', 0, 'Sabancı Holding'),
                    ('SISE', 'Şişecam;Türkiye Şişe', 0, 'Şişecam'),
                    ('TCELL', 'Turkcell', 0, 'Turkcell'),
                    ('TUPRS', 'Tüpraş;Türkiye Petrol Rafinerileri', 0, 'Tüpraş'),
                    ('YKBNK', 'Yapı Kredi;Yapı ve Kredi Bankası', 0, 'Yapı Kredi');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "Stocks",
                keyColumn: "Symbol",
                keyValues: new object[]
                {
                    "EREGL",
                    "FROTO",
                    "ISCTR",
                    "KCHOL",
                    "PGSUS",
                    "SAHOL",
                    "SISE",
                    "TCELL",
                    "TUPRS",
                    "YKBNK"
                });
        }
    }
}
