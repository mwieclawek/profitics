using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Profitics.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Profitics.Infrastructure.Persistence;

public sealed class AppDbContext : DbContext, IDataProtectionKeyContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
    {
    }

    public DbSet<CostCategory> CostCategories => Set<CostCategory>();
    public DbSet<CategorizationRule> CategorizationRules => Set<CategorizationRule>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<InvoiceLine> InvoiceLines => Set<InvoiceLine>();
    public DbSet<SalesImportBatch> SalesImportBatches => Set<SalesImportBatch>();
    public DbSet<SalesRecord> SalesRecords => Set<SalesRecord>();
    public DbSet<SalesProductRule> SalesProductRules => Set<SalesProductRule>();
    public DbSet<KsefSyncLog> KsefSyncLogs => Set<KsefSyncLog>();
    public DbSet<AppUser> AppUsers => Set<AppUser>();
    public DbSet<KsefConfiguration> KsefConfigurations => Set<KsefConfiguration>();
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
    }
}
