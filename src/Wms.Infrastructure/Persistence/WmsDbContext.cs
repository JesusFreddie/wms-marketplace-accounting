using Microsoft.EntityFrameworkCore;
using Wms.Domain.Entities;

namespace Wms.Infrastructure.Persistence;

public class WmsDbContext : DbContext
{
    public WmsDbContext(DbContextOptions<WmsDbContext> options)
        : base(options)
    {
    }

    public DbSet<Unit> Units => Set<Unit>();
    public DbSet<Warehouse> Warehouses => Set<Warehouse>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<MarketplaceSku> MarketplaceSkus => Set<MarketplaceSku>();

    public DbSet<Receipt> Receipts => Set<Receipt>();
    public DbSet<ReceiptLine> ReceiptLines => Set<ReceiptLine>();
    public DbSet<Sale> Sales => Set<Sale>();
    public DbSet<SaleLine> SaleLines => Set<SaleLine>();
    public DbSet<Issue> Issues => Set<Issue>();
    public DbSet<IssueLine> IssueLines => Set<IssueLine>();
    public DbSet<Capitalization> Capitalizations => Set<Capitalization>();
    public DbSet<CapitalizationLine> CapitalizationLines => Set<CapitalizationLine>();
    public DbSet<WriteOff> WriteOffs => Set<WriteOff>();
    public DbSet<WriteOffLine> WriteOffLines => Set<WriteOffLine>();
    public DbSet<Transfer> Transfers => Set<Transfer>();
    public DbSet<TransferLine> TransferLines => Set<TransferLine>();

    public DbSet<Lot> Lots => Set<Lot>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();
    public DbSet<LotConsumption> LotConsumptions => Set<LotConsumption>();
    public DbSet<TransitItem> TransitItems => Set<TransitItem>();
    public DbSet<ExpenseKind> ExpenseKinds => Set<ExpenseKind>();
    public DbSet<ExpenseEntry> ExpenseEntries => Set<ExpenseEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ConfigureCatalog(modelBuilder);
        ConfigureDocuments(modelBuilder);
        ConfigureStock(modelBuilder);
        ConfigureTransit(modelBuilder);
        ConfigureExpenses(modelBuilder);
    }

    private static void ConfigureCatalog(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Unit>(e =>
        {
            e.ToTable("Units");
            e.HasKey(x => x.Id);
            e.Property(x => x.OkeiCode).HasMaxLength(16).IsRequired();
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.ShortName).HasMaxLength(32).IsRequired();
            e.HasIndex(x => x.OkeiCode).IsUnique();
        });

        modelBuilder.Entity<Warehouse>(e =>
        {
            e.ToTable("Warehouses");
            e.HasKey(x => x.Id);
            e.Property(x => x.Code).HasMaxLength(32).IsRequired();
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16).IsRequired();
            e.HasIndex(x => x.Code).IsUnique();
        });

        modelBuilder.Entity<Product>(e =>
        {
            e.ToTable("Products");
            e.HasKey(x => x.Id);
            e.Property(x => x.Sku).HasMaxLength(64).IsRequired();
            e.Property(x => x.Name).HasMaxLength(300).IsRequired();
            e.Property(x => x.Barcode).HasMaxLength(64);
            e.Property(x => x.SearchText).HasMaxLength(2000).IsRequired();
            e.Property(x => x.VatRate).HasPrecision(5, 2);
            e.HasIndex(x => x.Sku).IsUnique();
            e.HasIndex(x => x.Name);
            // Пустые штрихкоды допустимы многократно; заполненные — уникальны.
            e.HasIndex(x => x.Barcode).IsUnique().HasFilter("\"Barcode\" IS NOT NULL");
            e.HasIndex(x => x.SearchText);
            e.HasOne(x => x.Unit)
                .WithMany()
                .HasForeignKey(x => x.UnitId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<MarketplaceSku>(e =>
        {
            e.ToTable("MarketplaceSkus");
            e.HasKey(x => x.Id);
            e.Property(x => x.Marketplace).HasConversion<string>().HasMaxLength(24).IsRequired();
            e.Property(x => x.ExternalSku).HasMaxLength(100).IsRequired();
            e.HasIndex(x => x.ExternalSku);
            e.HasIndex(x => new { x.Marketplace, x.ExternalSku }).IsUnique();
            e.HasOne(x => x.Product)
                .WithMany()
                .HasForeignKey(x => x.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }

    private static void ConfigureDocuments(ModelBuilder modelBuilder)
    {
        // ---- Receipt
        modelBuilder.Entity<Receipt>(e =>
        {
            e.ToTable("Receipts");
            e.HasKey(x => x.Id);
            e.Property(x => x.Number).HasMaxLength(32).IsRequired();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
            e.Property(x => x.Comment).HasMaxLength(1000);
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16).IsRequired();
            e.HasIndex(x => x.Number).IsUnique();
            e.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.ReceiptId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.TransitItems).WithOne().HasForeignKey(x => x.ReceiptId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ReceiptLine>(e =>
        {
            e.ToTable("ReceiptLines");
            e.HasKey(x => x.Id);
            ConfigureLine(e);
            e.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Unit>().WithMany().HasForeignKey(x => x.UnitId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.ReceiptId);
        });

        // ---- Sale
        modelBuilder.Entity<Sale>(e =>
        {
            e.ToTable("Sales");
            e.HasKey(x => x.Id);
            e.Property(x => x.Number).HasMaxLength(32).IsRequired();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
            e.Property(x => x.Comment).HasMaxLength(1000);
            e.Property(x => x.Marketplace).HasConversion<string>().HasMaxLength(24);
            e.Property(x => x.ExternalOrderId).HasMaxLength(100);
            e.Property(x => x.CommissionAmount).HasPrecision(18, 2);
            e.Property(x => x.LogisticsAmount).HasPrecision(18, 2);
            e.HasIndex(x => x.Number).IsUnique();
            e.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.SaleId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<SaleLine>(e =>
        {
            e.ToTable("SaleLines");
            e.HasKey(x => x.Id);
            ConfigureLine(e);
            e.Property(x => x.Marketplace).HasConversion<string>().HasMaxLength(24);
            e.Property(x => x.ExternalOrderId).HasMaxLength(100);
            // SQLite считает NULL-значения различными, поэтому несколько продаж без заказа допустимы.
            e.HasIndex(x => new { x.Marketplace, x.ExternalOrderId }).IsUnique();
            e.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Unit>().WithMany().HasForeignKey(x => x.UnitId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.SaleId);
        });

        // ---- Issue
        modelBuilder.Entity<Issue>(e =>
        {
            e.ToTable("Issues");
            e.HasKey(x => x.Id);
            e.Property(x => x.Number).HasMaxLength(32).IsRequired();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
            e.Property(x => x.Comment).HasMaxLength(1000);
            e.HasIndex(x => x.Number).IsUnique();
            e.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.IssueId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<IssueLine>(e =>
        {
            e.ToTable("IssueLines");
            e.HasKey(x => x.Id);
            ConfigureLine(e);
            e.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Unit>().WithMany().HasForeignKey(x => x.UnitId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.IssueId);
        });

        // ---- Capitalization
        modelBuilder.Entity<Capitalization>(e =>
        {
            e.ToTable("Capitalizations");
            e.HasKey(x => x.Id);
            e.Property(x => x.Number).HasMaxLength(32).IsRequired();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
            e.Property(x => x.Comment).HasMaxLength(1000);
            e.HasIndex(x => x.Number).IsUnique();
            e.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.CapitalizationId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<CapitalizationLine>(e =>
        {
            e.ToTable("CapitalizationLines");
            e.HasKey(x => x.Id);
            ConfigureLine(e);
            e.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Unit>().WithMany().HasForeignKey(x => x.UnitId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.CapitalizationId);
        });

        // ---- WriteOff
        modelBuilder.Entity<WriteOff>(e =>
        {
            e.ToTable("WriteOffs");
            e.HasKey(x => x.Id);
            e.Property(x => x.Number).HasMaxLength(32).IsRequired();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
            e.Property(x => x.Comment).HasMaxLength(1000);
            e.Property(x => x.Reason).HasConversion<string>().HasMaxLength(24).IsRequired();
            e.HasIndex(x => x.Number).IsUnique();
            e.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.WriteOffId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<WriteOffLine>(e =>
        {
            e.ToTable("WriteOffLines");
            e.HasKey(x => x.Id);
            ConfigureLine(e);
            e.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Unit>().WithMany().HasForeignKey(x => x.UnitId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.WriteOffId);
        });

        // ---- Transfer
        modelBuilder.Entity<Transfer>(e =>
        {
            e.ToTable("Transfers");
            e.HasKey(x => x.Id);
            e.Property(x => x.Number).HasMaxLength(32).IsRequired();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
            e.Property(x => x.Comment).HasMaxLength(1000);
            e.Ignore(x => x.WarehouseId);
            e.HasIndex(x => x.Number).IsUnique();
            e.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.WarehouseFromId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.WarehouseToId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.TransferId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<TransferLine>(e =>
        {
            e.ToTable("TransferLines");
            e.HasKey(x => x.Id);
            ConfigureLine(e);
            e.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Unit>().WithMany().HasForeignKey(x => x.UnitId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.TransferId);
        });
    }

    private static void ConfigureLine<TLine>(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<TLine> e)
        where TLine : class
    {
        e.Property(nameof(ReceiptLine.Quantity)).HasPrecision(18, 3);
        e.Property(nameof(ReceiptLine.ConversionFactor)).HasPrecision(18, 6);
        e.Property(nameof(ReceiptLine.Price)).HasPrecision(18, 4);
        e.Property(nameof(ReceiptLine.Amount)).HasPrecision(18, 4);
        e.HasIndex(nameof(ReceiptLine.ProductId));
    }

    private static void ConfigureTransit(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TransitItem>(e =>
        {
            e.ToTable("TransitItems");
            e.HasKey(x => x.Id);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
            e.Property(x => x.Quantity).HasPrecision(18, 3);
            e.Property(x => x.Price).HasPrecision(18, 4);
            e.Property(x => x.Amount).HasPrecision(18, 4);
            e.HasIndex(x => x.ReceiptLineId).IsUnique();
            e.HasIndex(x => x.ReceiptId);
            e.HasIndex(x => x.ProductId);
            e.HasIndex(x => x.WarehouseId);
            e.HasIndex(x => x.ExpectedDeliveryDate);
            e.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Unit>().WithMany().HasForeignKey(x => x.UnitId).OnDelete(DeleteBehavior.Restrict);
        });
    }

    private static void ConfigureExpenses(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ExpenseKind>(e =>
        {
            e.ToTable("ExpenseKinds");
            e.HasKey(x => x.Id);
            e.Property(x => x.Code).HasMaxLength(32).IsRequired();
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.HasIndex(x => x.Code).IsUnique();
        });

        modelBuilder.Entity<ExpenseEntry>(e =>
        {
            e.ToTable("ExpenseEntries");
            e.HasKey(x => x.Id);
            e.Property(x => x.Amount).HasPrecision(18, 2);
            e.Property(x => x.VatAmount).HasPrecision(18, 2);
            e.Property(x => x.Currency).HasMaxLength(8).IsRequired();
            e.Property(x => x.Period).HasMaxLength(7).IsRequired();
            e.Property(x => x.DocumentNumber).HasMaxLength(64);
            e.Property(x => x.Comment).HasMaxLength(1000);
            e.Property(x => x.ExternalKey).HasMaxLength(200);
            e.Property(x => x.Source).HasConversion<string>().HasMaxLength(16).IsRequired();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
            e.Property(x => x.Marketplace).HasConversion<string>().HasMaxLength(24);

            e.HasIndex(x => x.ExpenseDate);
            e.HasIndex(x => x.Period);
            e.HasIndex(x => x.ExpenseKindId);
            e.HasIndex(x => x.Marketplace);
            e.HasIndex(x => x.SaleId);
            e.HasIndex(x => x.SaleLineId);
            e.HasIndex(x => x.ProductId);
            e.HasIndex(x => x.ReversalOfEntryId);
            // Ключ идемпотентности уникален там, где задан.
            e.HasIndex(x => new { x.ExternalKey, x.Marketplace })
                .IsUnique()
                .HasFilter("\"ExternalKey\" IS NOT NULL");

            e.HasOne(x => x.Kind).WithMany().HasForeignKey(x => x.ExpenseKindId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Sale>().WithMany().HasForeignKey(x => x.SaleId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<SaleLine>().WithMany().HasForeignKey(x => x.SaleLineId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<ExpenseEntry>().WithMany().HasForeignKey(x => x.ReversalOfEntryId).OnDelete(DeleteBehavior.Restrict);
        });
    }

    private static void ConfigureStock(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Lot>(e =>
        {
            e.ToTable("Lots");
            e.HasKey(x => x.Id);
            e.Property(x => x.UnitCost).HasPrecision(18, 4);
            e.Property(x => x.InitialQuantity).HasPrecision(18, 3);
            e.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.WarehouseId, x.ProductId, x.DocDate });
            e.HasIndex(x => x.ReceiptLineId);
            e.HasIndex(x => x.CapitalizationLineId);
            e.HasIndex(x => x.TransferLineId);
        });

        modelBuilder.Entity<StockMovement>(e =>
        {
            e.ToTable("StockMovements");
            e.HasKey(x => x.Id);
            e.Property(x => x.DocType).HasConversion<string>().HasMaxLength(24).IsRequired();
            e.Property(x => x.Quantity).HasPrecision(18, 3);
            e.Property(x => x.Amount).HasPrecision(18, 4);
            e.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Lot>().WithMany().HasForeignKey(x => x.LotId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<StockMovement>().WithMany().HasForeignKey(x => x.ReversalOfMovementId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Consumptions).WithOne().HasForeignKey(x => x.MovementId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.DocType, x.DocumentId });
            e.HasIndex(x => new { x.WarehouseId, x.ProductId, x.DocDate });
            e.HasIndex(x => x.DocDate);
            e.HasIndex(x => x.LotId);
            e.HasIndex(x => x.ReversalOfMovementId);
        });

        modelBuilder.Entity<LotConsumption>(e =>
        {
            e.ToTable("LotConsumptions");
            e.HasKey(x => x.Id);
            e.Property(x => x.Quantity).HasPrecision(18, 3);
            e.Property(x => x.UnitCost).HasPrecision(18, 4);
            e.Property(x => x.Amount).HasPrecision(18, 4);
            e.HasOne<Lot>().WithMany().HasForeignKey(x => x.LotId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.LotId);
            e.HasIndex(x => x.MovementId);
        });
    }
}
