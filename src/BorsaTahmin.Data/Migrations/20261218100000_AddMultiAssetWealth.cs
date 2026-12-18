using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BorsaTahmin.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddMultiAssetWealth : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                CREATE TABLE IF NOT EXISTS "ApiConnections" (
                    "Id" TEXT NOT NULL CONSTRAINT "PK_ApiConnections" PRIMARY KEY,
                    "UserEmail" TEXT NOT NULL,
                    "ProviderName" TEXT NOT NULL,
                    "Scope" INTEGER NOT NULL,
                    "MaskedKey" TEXT NOT NULL,
                    "EncryptedPayload" TEXT NOT NULL,
                    "IsReadOnlyConfirmed" INTEGER NOT NULL,
                    "UpdatedAtUtc" TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS "IX_ApiConnections_UserEmail_ProviderName_Scope"
                    ON "ApiConnections" ("UserEmail", "ProviderName", "Scope");

                CREATE TABLE IF NOT EXISTS "AssetQuotes" (
                    "Symbol" TEXT NOT NULL CONSTRAINT "PK_AssetQuotes" PRIMARY KEY,
                    "AssetClass" INTEGER NOT NULL,
                    "Currency" TEXT NOT NULL,
                    "Price" TEXT NOT NULL,
                    "PriceTry" TEXT NOT NULL,
                    "ChangePercent" REAL NOT NULL,
                    "Source" TEXT NOT NULL,
                    "UpdatedAtUtc" TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS "FxRates" (
                    "BaseCurrency" TEXT NOT NULL,
                    "TargetCurrency" TEXT NOT NULL,
                    "Rate" TEXT NOT NULL,
                    "RateDate" TEXT NOT NULL,
                    "Source" TEXT NOT NULL,
                    "UpdatedAtUtc" TEXT NOT NULL,
                    CONSTRAINT "PK_FxRates" PRIMARY KEY ("BaseCurrency", "TargetCurrency")
                );

                CREATE TABLE IF NOT EXISTS "WealthAssets" (
                    "Id" TEXT NOT NULL CONSTRAINT "PK_WealthAssets" PRIMARY KEY,
                    "Symbol" TEXT NOT NULL,
                    "Name" TEXT NOT NULL,
                    "AssetClass" INTEGER NOT NULL,
                    "Currency" TEXT NOT NULL,
                    "DataSource" TEXT NOT NULL,
                    "IsCustom" INTEGER NOT NULL
                );
                CREATE UNIQUE INDEX IF NOT EXISTS "IX_WealthAssets_Symbol" ON "WealthAssets" ("Symbol");

                CREATE TABLE IF NOT EXISTS "WealthLiabilities" (
                    "Id" TEXT NOT NULL CONSTRAINT "PK_WealthLiabilities" PRIMARY KEY,
                    "UserEmail" TEXT NOT NULL,
                    "PortfolioId" TEXT NOT NULL,
                    "Title" TEXT NOT NULL,
                    "Currency" TEXT NOT NULL,
                    "PrincipalAmount" TEXT NOT NULL,
                    "InterestRate" TEXT NOT NULL,
                    "RemainingInstallments" INTEGER NOT NULL,
                    "MonthlyPayment" TEXT NOT NULL,
                    "NextPaymentDate" TEXT NOT NULL,
                    "CreatedAtUtc" TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS "IX_WealthLiabilities_UserEmail" ON "WealthLiabilities" ("UserEmail");

                CREATE TABLE IF NOT EXISTS "WealthPortfolios" (
                    "Id" TEXT NOT NULL CONSTRAINT "PK_WealthPortfolios" PRIMARY KEY,
                    "UserEmail" TEXT NOT NULL,
                    "Name" TEXT NOT NULL,
                    "PortfolioType" INTEGER NOT NULL,
                    "IsIncludedInNetWorth" INTEGER NOT NULL,
                    "CreatedAtUtc" TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS "IX_WealthPortfolios_UserEmail" ON "WealthPortfolios" ("UserEmail");

                CREATE TABLE IF NOT EXISTS "WealthTransactions" (
                    "Id" TEXT NOT NULL CONSTRAINT "PK_WealthTransactions" PRIMARY KEY,
                    "PortfolioId" TEXT NOT NULL,
                    "AssetId" TEXT NOT NULL,
                    "TransactionType" INTEGER NOT NULL,
                    "Quantity" TEXT NOT NULL,
                    "UnitPrice" TEXT NOT NULL,
                    "FeeAmount" TEXT NOT NULL,
                    "TransactionCurrency" TEXT NOT NULL,
                    "FxRateToTry" TEXT NOT NULL,
                    "ExecutedAtUtc" TEXT NOT NULL,
                    "Notes" TEXT NULL,
                    "AnnualInterestRate" TEXT NULL,
                    "MaturityDays" INTEGER NULL,
                    "WithholdingTaxRate" TEXT NULL,
                    "StateContributionRate" TEXT NULL
                );
                CREATE INDEX IF NOT EXISTS "IX_WealthTransactions_PortfolioId_ExecutedAtUtc"
                    ON "WealthTransactions" ("PortfolioId", "ExecutedAtUtc");
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DROP TABLE IF EXISTS "ApiConnections";
                DROP TABLE IF EXISTS "AssetQuotes";
                DROP TABLE IF EXISTS "FxRates";
                DROP TABLE IF EXISTS "WealthAssets";
                DROP TABLE IF EXISTS "WealthLiabilities";
                DROP TABLE IF EXISTS "WealthPortfolios";
                DROP TABLE IF EXISTS "WealthTransactions";
                """);
        }
    }
}
