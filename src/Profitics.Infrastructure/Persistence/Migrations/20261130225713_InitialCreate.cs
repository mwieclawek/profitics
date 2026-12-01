using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Profitics.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CostCategories",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Code = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    SalesGroupCorrelation = table.Column<int>(type: "int", nullable: false),
                    IsSystem = table.Column<bool>(type: "bit", nullable: false),
                    DisplayOrder = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CostCategories", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "KsefSyncLogs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StartedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    CompletedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    FetchedCount = table.Column<int>(type: "int", nullable: false),
                    ImportedCount = table.Column<int>(type: "int", nullable: false),
                    SkippedDuplicateCount = table.Column<int>(type: "int", nullable: false),
                    ErrorMessage = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KsefSyncLogs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SalesImportBatches",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FileName = table.Column<string>(type: "nvarchar(260)", maxLength: 260, nullable: false),
                    CsvSha256Hash = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                    RawCsvBlobPath = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    DateFrom = table.Column<DateOnly>(type: "date", nullable: false),
                    DateTo = table.Column<DateOnly>(type: "date", nullable: false),
                    RowCount = table.Column<int>(type: "int", nullable: false),
                    ImportedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalesImportBatches", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SalesProductRules",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MatchType = table.Column<int>(type: "int", nullable: false),
                    Pattern = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    TargetSalesCategory = table.Column<int>(type: "int", nullable: false),
                    Priority = table.Column<int>(type: "int", nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalesProductRules", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CategorizationRules",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RuleType = table.Column<int>(type: "int", nullable: false),
                    Pattern = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    TargetCategoryId = table.Column<int>(type: "int", nullable: false),
                    Priority = table.Column<int>(type: "int", nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CategorizationRules", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CategorizationRules_CostCategories_TargetCategoryId",
                        column: x => x.TargetCategoryId,
                        principalTable: "CostCategories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Invoices",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    KsefNumber = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    XmlSha256Hash = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                    InvoiceNumber = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    SupplierNip = table.Column<string>(type: "char(10)", unicode: false, fixedLength: true, maxLength: 10, nullable: false),
                    SupplierName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    BuyerNip = table.Column<string>(type: "char(10)", unicode: false, fixedLength: true, maxLength: 10, nullable: true),
                    IssueDate = table.Column<DateOnly>(type: "date", nullable: false),
                    SaleDate = table.Column<DateOnly>(type: "date", nullable: true),
                    DueDate = table.Column<DateOnly>(type: "date", nullable: false),
                    IsDueDateEstimated = table.Column<bool>(type: "bit", nullable: false),
                    Currency = table.Column<string>(type: "char(3)", unicode: false, fixedLength: true, maxLength: 3, nullable: false),
                    TotalNet = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    TotalVat = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    TotalGross = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    PaidAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    PaidAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: true),
                    PaymentStatus = table.Column<int>(type: "int", nullable: false),
                    CategoryId = table.Column<int>(type: "int", nullable: false),
                    CategorizationSource = table.Column<int>(type: "int", nullable: false),
                    IngestionSource = table.Column<int>(type: "int", nullable: false),
                    RawXmlBlobPath = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    ImportedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Invoices", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Invoices_CostCategories_CategoryId",
                        column: x => x.CategoryId,
                        principalTable: "CostCategories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SalesRecords",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BatchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SaleDate = table.Column<DateOnly>(type: "date", nullable: false),
                    ReceiptNumber = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ProductName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    NormalizedProductName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    Quantity = table.Column<decimal>(type: "decimal(10,3)", precision: 10, scale: 3, nullable: false),
                    NetSales = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    GrossSales = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    DiscountAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    GrossWithoutDiscount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    PosProfit = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    TheoreticalCost = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    SalesCategory = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalesRecords", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SalesRecords_SalesImportBatches_BatchId",
                        column: x => x.BatchId,
                        principalTable: "SalesImportBatches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "InvoiceLines",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InvoiceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LineNumber = table.Column<int>(type: "int", nullable: false),
                    ProductName = table.Column<string>(type: "nvarchar(512)", maxLength: 512, nullable: false),
                    NormalizedProductName = table.Column<string>(type: "nvarchar(512)", maxLength: 512, nullable: false),
                    UnitOfMeasure = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Quantity = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    UnitNetPrice = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    NetAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    VatRateCode = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    VatAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    GrossAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceLines", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InvoiceLines_Invoices_InvoiceId",
                        column: x => x.InvoiceId,
                        principalTable: "Invoices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.InsertData(
                table: "CostCategories",
                columns: new[] { "Id", "Code", "DisplayOrder", "IsSystem", "Name", "SalesGroupCorrelation" },
                values: new object[,]
                {
                    { 1, "KITCHEN", 1, true, "Kuchnia", 1 },
                    { 2, "BAR", 2, true, "Bar", 2 },
                    { 3, "UTILITIES", 3, true, "Media", 0 },
                    { 4, "RENT_FIXED", 4, true, "Czynsz i stałe", 0 },
                    { 5, "CHEMICALS_PACKAGING", 5, true, "Chemia i opakowania", 0 },
                    { 6, "OTHER", 6, true, "Inne", 0 },
                    { 7, "UNASSIGNED", 99, true, "Do przypisania", 0 }
                });

            migrationBuilder.InsertData(
                table: "SalesProductRules",
                columns: new[] { "Id", "CreatedAtUtc", "IsActive", "MatchType", "Pattern", "Priority", "TargetSalesCategory" },
                values: new object[,]
                {
                    { new Guid("20000000-0000-0000-0000-000000000001"), new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), true, 2, "NAPIWEK", 1, 4 },
                    { new Guid("20000000-0000-0000-0000-000000000002"), new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), true, 2, "TIP", 2, 4 },
                    { new Guid("20000000-0000-0000-0000-000000000003"), new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), true, 2, "OPAKOWAN", 5, 3 },
                    { new Guid("20000000-0000-0000-0000-000000000004"), new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), true, 2, "KAWA", 10, 2 },
                    { new Guid("20000000-0000-0000-0000-000000000005"), new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), true, 2, "HERBATA", 11, 2 },
                    { new Guid("20000000-0000-0000-0000-000000000006"), new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), true, 2, "PIWO", 12, 2 },
                    { new Guid("20000000-0000-0000-0000-000000000007"), new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), true, 2, "WINO", 13, 2 },
                    { new Guid("20000000-0000-0000-0000-000000000008"), new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), true, 2, "WODA", 14, 2 },
                    { new Guid("20000000-0000-0000-0000-000000000009"), new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), true, 2, "WODY", 15, 2 },
                    { new Guid("20000000-0000-0000-0000-000000000010"), new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), true, 2, "SOK", 16, 2 },
                    { new Guid("20000000-0000-0000-0000-000000000011"), new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), true, 2, "LEMONIAD", 17, 2 },
                    { new Guid("20000000-0000-0000-0000-000000000012"), new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), true, 2, "DRINK", 18, 2 },
                    { new Guid("20000000-0000-0000-0000-000000000013"), new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), true, 2, "APEROL", 19, 2 },
                    { new Guid("20000000-0000-0000-0000-000000000014"), new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), true, 2, "DANIE", 20, 1 },
                    { new Guid("20000000-0000-0000-0000-000000000015"), new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), true, 2, "ZUPA", 21, 1 },
                    { new Guid("20000000-0000-0000-0000-000000000016"), new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), true, 2, "PIZZA", 22, 1 },
                    { new Guid("20000000-0000-0000-0000-000000000017"), new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), true, 2, "BURGER", 23, 1 },
                    { new Guid("20000000-0000-0000-0000-000000000018"), new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), true, 2, "SAŁAT", 24, 1 },
                    { new Guid("20000000-0000-0000-0000-000000000019"), new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), true, 2, "ŁOSOŚ", 25, 1 },
                    { new Guid("20000000-0000-0000-0000-000000000020"), new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), true, 2, "DESER", 26, 1 }
                });

            migrationBuilder.InsertData(
                table: "CategorizationRules",
                columns: new[] { "Id", "CreatedAtUtc", "IsActive", "Pattern", "Priority", "RuleType", "TargetCategoryId" },
                values: new object[,]
                {
                    { new Guid("10000000-0000-0000-0000-000000000001"), new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), true, "łosoś", 10, 2, 1 },
                    { new Guid("10000000-0000-0000-0000-000000000002"), new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), true, "masło", 11, 2, 1 },
                    { new Guid("10000000-0000-0000-0000-000000000003"), new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), true, "wołowin", 12, 2, 1 },
                    { new Guid("10000000-0000-0000-0000-000000000004"), new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), true, "mąka", 13, 2, 1 },
                    { new Guid("10000000-0000-0000-0000-000000000005"), new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), true, "oliwa", 14, 2, 1 },
                    { new Guid("10000000-0000-0000-0000-000000000006"), new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), true, "kawa", 20, 2, 2 },
                    { new Guid("10000000-0000-0000-0000-000000000007"), new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), true, "piwo", 21, 2, 2 },
                    { new Guid("10000000-0000-0000-0000-000000000008"), new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), true, "wino", 22, 2, 2 },
                    { new Guid("10000000-0000-0000-0000-000000000009"), new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), true, "tonik", 23, 2, 2 },
                    { new Guid("10000000-0000-0000-0000-000000000010"), new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), true, "rękawiczk", 30, 2, 5 },
                    { new Guid("10000000-0000-0000-0000-000000000011"), new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), true, "pojemnik", 31, 2, 5 },
                    { new Guid("10000000-0000-0000-0000-000000000012"), new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), true, "detergent", 32, 2, 5 },
                    { new Guid("10000000-0000-0000-0000-000000000013"), new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), true, "energia elektryczna", 40, 2, 3 },
                    { new Guid("10000000-0000-0000-0000-000000000014"), new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), true, "czynsz", 50, 2, 4 }
                });

            migrationBuilder.CreateIndex(
                name: "IX_CategorizationRules_TargetCategoryId",
                table: "CategorizationRules",
                column: "TargetCategoryId");

            migrationBuilder.CreateIndex(
                name: "IX_CategorizationRules_Type_Active_Priority",
                table: "CategorizationRules",
                columns: new[] { "RuleType", "IsActive", "Priority" });

            migrationBuilder.CreateIndex(
                name: "UX_CostCategories_Code",
                table: "CostCategories",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceLines_InvoiceId_Product",
                table: "InvoiceLines",
                columns: new[] { "InvoiceId", "NormalizedProductName", "UnitOfMeasure" })
                .Annotation("SqlServer:Include", new[] { "ProductName", "UnitNetPrice", "LineNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_CategoryId",
                table: "Invoices",
                column: "CategoryId");

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_IssueDate_CategoryId",
                table: "Invoices",
                columns: new[] { "IssueDate", "CategoryId" })
                .Annotation("SqlServer:Include", new[] { "TotalNet", "TotalVat", "TotalGross" });

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_PaymentStatus_DueDate",
                table: "Invoices",
                columns: new[] { "PaymentStatus", "DueDate" })
                .Annotation("SqlServer:Include", new[] { "TotalGross", "PaidAmount", "SupplierName", "InvoiceNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_SupplierNip_IssueDate",
                table: "Invoices",
                columns: new[] { "SupplierNip", "IssueDate", "ImportedAtUtc" })
                .Annotation("SqlServer:Include", new[] { "InvoiceNumber", "SupplierName" });

            migrationBuilder.CreateIndex(
                name: "UX_Invoices_KsefNumber",
                table: "Invoices",
                column: "KsefNumber",
                unique: true,
                filter: "[KsefNumber] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UX_Invoices_XmlSha256Hash",
                table: "Invoices",
                column: "XmlSha256Hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_KsefSyncLogs_StartedAtUtc",
                table: "KsefSyncLogs",
                column: "StartedAtUtc",
                descending: new bool[0]);

            migrationBuilder.CreateIndex(
                name: "UX_SalesImportBatches_CsvSha256Hash",
                table: "SalesImportBatches",
                column: "CsvSha256Hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SalesProductRules_Active_MatchType_Priority",
                table: "SalesProductRules",
                columns: new[] { "IsActive", "MatchType", "Priority" });

            migrationBuilder.CreateIndex(
                name: "IX_SalesRecords_BatchId",
                table: "SalesRecords",
                column: "BatchId");

            migrationBuilder.CreateIndex(
                name: "IX_SalesRecords_SaleDate_SalesCategory",
                table: "SalesRecords",
                columns: new[] { "SaleDate", "SalesCategory" })
                .Annotation("SqlServer:Include", new[] { "NetSales", "GrossSales", "DiscountAmount", "TheoreticalCost" });

            migrationBuilder.CreateIndex(
                name: "UX_SalesRecords_SaleDate_Receipt_Product",
                table: "SalesRecords",
                columns: new[] { "SaleDate", "ReceiptNumber", "NormalizedProductName" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CategorizationRules");

            migrationBuilder.DropTable(
                name: "InvoiceLines");

            migrationBuilder.DropTable(
                name: "KsefSyncLogs");

            migrationBuilder.DropTable(
                name: "SalesProductRules");

            migrationBuilder.DropTable(
                name: "SalesRecords");

            migrationBuilder.DropTable(
                name: "Invoices");

            migrationBuilder.DropTable(
                name: "SalesImportBatches");

            migrationBuilder.DropTable(
                name: "CostCategories");
        }
    }
}
