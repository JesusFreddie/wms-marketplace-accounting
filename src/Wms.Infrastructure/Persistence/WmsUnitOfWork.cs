using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Wms.Application.Abstractions;
using Wms.Application.Models;
using Wms.Application.Services;
using Wms.Domain.Entities;
using Wms.Domain.Enums;

namespace Wms.Infrastructure.Persistence;

public sealed class WmsUnitOfWorkFactory : IWmsUnitOfWorkFactory
{
    private readonly Func<WmsDbContext> _createContext;

    public WmsUnitOfWorkFactory(IDbContextFactory<WmsDbContext> factory)
    {
        _createContext = factory.CreateDbContext;
    }

    private WmsUnitOfWorkFactory(Func<WmsDbContext> createContext)
    {
        _createContext = createContext;
    }

    /// <summary>Создание фабрики по готовым опциям (используется в тестах).</summary>
    public static WmsUnitOfWorkFactory FromOptions(DbContextOptions<WmsDbContext> options) =>
        new(() => new WmsDbContext(options));

    public IWmsUnitOfWork Create() => new WmsUnitOfWork(_createContext());
}

public sealed class WmsUnitOfWork : IWmsUnitOfWork
{
    private readonly WmsDbContext _context;

    public WmsUnitOfWork(WmsDbContext context)
    {
        _context = context;
        Units = new UnitRepository(context);
        Warehouses = new WarehouseRepository(context);
        Products = new ProductRepository(context);
        MarketplaceSkus = new MarketplaceSkuRepository(context);
        ProductSearch = new ProductSearchRepository(context);
        Receipts = new ReceiptRepository(context);
        Sales = new SaleRepository(context);
        Issues = new IssueRepository(context);
        Capitalizations = new CapitalizationRepository(context);
        WriteOffs = new WriteOffRepository(context);
        Transfers = new TransferRepository(context);
        Movements = new StockMovementRepository(context);
        Lots = new LotRepository(context);
        LotConsumptions = new LotConsumptionRepository(context);
        TransitItems = new TransitItemRepository(context);
        ExpenseKinds = new ExpenseKindRepository(context);
        Expenses = new ExpenseEntryRepository(context);
    }

    public IUnitRepository Units { get; }
    public IWarehouseRepository Warehouses { get; }
    public IProductRepository Products { get; }
    public IMarketplaceSkuRepository MarketplaceSkus { get; }
    public IProductSearchRepository ProductSearch { get; }
    public IReceiptRepository Receipts { get; }
    public ISaleRepository Sales { get; }
    public IIssueRepository Issues { get; }
    public ICapitalizationRepository Capitalizations { get; }
    public IWriteOffRepository WriteOffs { get; }
    public ITransferRepository Transfers { get; }
    public IStockMovementRepository Movements { get; }
    public ILotRepository Lots { get; }
    public ILotConsumptionRepository LotConsumptions { get; }
    public ITransitItemRepository TransitItems { get; }
    public IExpenseKindRepository ExpenseKinds { get; }
    public IExpenseEntryRepository Expenses { get; }

    public Task<int> SaveChangesAsync(CancellationToken ct = default) => _context.SaveChangesAsync(ct);

    public async Task<IUnitOfWorkTransaction> BeginTransactionAsync(CancellationToken ct = default)
    {
        var tx = await _context.Database.BeginTransactionAsync(ct);
        return new EfUnitOfWorkTransaction(tx);
    }

    public ValueTask DisposeAsync() => _context.DisposeAsync();

    private sealed class EfUnitOfWorkTransaction : IUnitOfWorkTransaction
    {
        private readonly IDbContextTransaction _tx;
        private bool _completed;

        public EfUnitOfWorkTransaction(IDbContextTransaction tx)
        {
            _tx = tx;
        }

        public async Task CommitAsync(CancellationToken ct = default)
        {
            await _tx.CommitAsync(ct);
            _completed = true;
        }

        public async Task RollbackAsync(CancellationToken ct = default)
        {
            await _tx.RollbackAsync(ct);
            _completed = true;
        }

        public async ValueTask DisposeAsync()
        {
            if (!_completed)
            {
                try
                {
                    await _tx.RollbackAsync();
                }
                catch
                {
                    // Транзакция могла быть уже отменена при закрытии соединения.
                }
            }

            await _tx.DisposeAsync();
        }
    }
}

// --------------------------------------------------------------------- Справочники

internal sealed class UnitRepository : IUnitRepository
{
    private readonly WmsDbContext _ctx;
    public UnitRepository(WmsDbContext ctx) => _ctx = ctx;

    public Task<List<Unit>> GetAllAsync(CancellationToken ct = default) =>
        _ctx.Units.AsNoTracking().OrderBy(u => u.Id).ToListAsync(ct);

    public Task<Unit?> GetByIdAsync(int id, CancellationToken ct = default) =>
        _ctx.Units.FirstOrDefaultAsync(u => u.Id == id, ct);

    public Task<bool> IsOkeiCodeTakenAsync(string okeiCode, int? excludeId, CancellationToken ct = default) =>
        _ctx.Units.AnyAsync(u => u.OkeiCode == okeiCode && (excludeId == null || u.Id != excludeId.Value), ct);

    public void Add(Unit unit) => _ctx.Units.Add(unit);
}

internal sealed class WarehouseRepository : IWarehouseRepository
{
    private readonly WmsDbContext _ctx;
    public WarehouseRepository(WmsDbContext ctx) => _ctx = ctx;

    public Task<List<Warehouse>> GetAllAsync(CancellationToken ct = default) =>
        _ctx.Warehouses.AsNoTracking().OrderBy(w => w.Id).ToListAsync(ct);

    public Task<Warehouse?> GetByIdAsync(int id, CancellationToken ct = default) =>
        _ctx.Warehouses.FirstOrDefaultAsync(w => w.Id == id, ct);

    public Task<bool> IsCodeTakenAsync(string code, int? excludeId, CancellationToken ct = default) =>
        _ctx.Warehouses.AnyAsync(w => w.Code == code && (excludeId == null || w.Id != excludeId.Value), ct);

    public void Add(Warehouse warehouse) => _ctx.Warehouses.Add(warehouse);
}

internal sealed class ProductRepository : IProductRepository
{
    private readonly WmsDbContext _ctx;
    public ProductRepository(WmsDbContext ctx) => _ctx = ctx;

    public Task<List<Product>> GetAllAsync(CancellationToken ct = default) =>
        _ctx.Products.AsNoTracking().Include(p => p.Unit).OrderBy(p => p.Sku).ToListAsync(ct);

    public Task<Product?> GetByIdAsync(int id, CancellationToken ct = default) =>
        _ctx.Products.Include(p => p.Unit).FirstOrDefaultAsync(p => p.Id == id, ct);

    public Task<bool> IsSkuTakenAsync(string sku, int? excludeId, CancellationToken ct = default) =>
        _ctx.Products.AnyAsync(p => p.Sku == sku && (excludeId == null || p.Id != excludeId.Value), ct);

    public Task<bool> IsBarcodeTakenAsync(string barcode, int? excludeId, CancellationToken ct = default) =>
        _ctx.Products.AnyAsync(p => p.Barcode == barcode && (excludeId == null || p.Id != excludeId.Value), ct);

    public void Add(Product product) => _ctx.Products.Add(product);
}

internal sealed class MarketplaceSkuRepository : IMarketplaceSkuRepository
{
    private readonly WmsDbContext _ctx;
    public MarketplaceSkuRepository(WmsDbContext ctx) => _ctx = ctx;

    public Task<List<MarketplaceSku>> GetAllAsync(CancellationToken ct = default) =>
        _ctx.MarketplaceSkus.AsNoTracking()
            .Include(m => m.Product)
            .OrderBy(m => m.ProductId).ThenBy(m => m.Marketplace)
            .ToListAsync(ct);

    public Task<MarketplaceSku?> GetByIdAsync(int id, CancellationToken ct = default) =>
        _ctx.MarketplaceSkus.Include(m => m.Product).FirstOrDefaultAsync(m => m.Id == id, ct);

    public Task<List<MarketplaceSku>> ListByProductAsync(int productId, CancellationToken ct = default) =>
        _ctx.MarketplaceSkus.AsNoTracking()
            .Where(m => m.ProductId == productId)
            .OrderBy(m => m.Id)
            .ToListAsync(ct);

    public Task<bool> IsExternalSkuTakenAsync(
        Marketplace marketplace, string externalSku, int? excludeId, CancellationToken ct = default) =>
        _ctx.MarketplaceSkus.AnyAsync(
            m => m.Marketplace == marketplace && m.ExternalSku == externalSku &&
                 (excludeId == null || m.Id != excludeId.Value), ct);

    public void Add(MarketplaceSku item) => _ctx.MarketplaceSkus.Add(item);
}

internal sealed class ProductSearchRow
{
    public int ProductId { get; set; }
    public string Sku { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int UnitId { get; set; }
    public string UnitShortName { get; set; } = string.Empty;
    public decimal VatRate { get; set; }
    public double? StockAtWarehouse { get; set; }
    public decimal? LastPurchasePrice { get; set; }
    public bool IsActive { get; set; }
    public string? Barcode { get; set; }
    public int Relevance { get; set; }
}

internal sealed class ProductExternalRow
{
    public int ProductId { get; set; }
    public Marketplace Marketplace { get; set; }
    public string ExternalSku { get; set; } = string.Empty;
}

internal sealed class ProductSearchRepository : IProductSearchRepository
{
    private readonly WmsDbContext _ctx;
    public ProductSearchRepository(WmsDbContext ctx) => _ctx = ctx;

    public async Task<ProductSearchResult> SearchAsync(ProductSearchQuery query, CancellationToken ct = default)
    {
        var terms = ProductSearchText.Tokenize(query.Text);
        var rawLower = (query.Text ?? string.Empty).Trim().ToLowerInvariant();
        var normQuery = ProductSearchText.NormalizeQuery(query.Text);
        var hasText = normQuery.Length > 0;
        var numericOnly = ProductSearchText.IsNumericOnly(terms);

        IQueryable<Product> products = _ctx.Products.AsNoTracking();
        if (!query.IncludeInactive)
            products = products.Where(p => p.IsActive);
        if (query.UnitId is int unitId)
            products = products.Where(p => p.UnitId == unitId);
        if (query.Marketplace is Marketplace marketplace)
        {
            products = products.Where(p =>
                _ctx.MarketplaceSkus.Any(m => m.ProductId == p.Id && m.Marketplace == marketplace));
        }

        if (terms.Length > 0)
        {
            foreach (var term in terms)
            {
                var t = term;
                if (numericOnly)
                {
                    products = products.Where(p =>
                        p.Sku.Contains(t) || (p.Barcode != null && p.Barcode.Contains(t)));
                }
                else
                {
                    products = products.Where(p => p.SearchText.Contains(t));
                }
            }
        }

        if (query.OnlyInStock)
        {
            if (query.WarehouseId is int stockWarehouseId)
            {
                products = products.Where(p =>
                    _ctx.StockMovements
                        .Where(m => m.ProductId == p.Id && m.WarehouseId == stockWarehouseId)
                        .Sum(m => (double)m.Quantity) > 0);
            }
            else
            {
                products = products.Where(p =>
                    _ctx.StockMovements
                        .Where(m => m.ProductId == p.Id)
                        .Sum(m => (double)m.Quantity) > 0);
            }
        }

        var totalCount = await products.CountAsync(ct);

        IQueryable<ProductSearchRow> rows = query.WarehouseId is int wid
            ? ProjectRows(products, wid, rawLower, normQuery, hasText)
            : ProjectRows(products, null, rawLower, normQuery, hasText);

        rows = query.Sort switch
        {
            ProductSearchSort.Sku => rows.OrderBy(r => r.Sku).ThenBy(r => r.ProductId),
            ProductSearchSort.Name => rows.OrderBy(r => r.Name).ThenBy(r => r.Sku).ThenBy(r => r.ProductId),
            ProductSearchSort.StockDesc => query.WarehouseId is not null
                ? rows.OrderByDescending(r => r.StockAtWarehouse).ThenBy(r => r.Sku).ThenBy(r => r.ProductId)
                : rows.OrderByDescending(r =>
                        _ctx.StockMovements.Where(m => m.ProductId == r.ProductId)
                            .Sum(m => (double)m.Quantity))
                    .ThenBy(r => r.Sku).ThenBy(r => r.ProductId),
            _ => hasText
                ? rows.OrderBy(r => r.Relevance).ThenBy(r => r.Sku).ThenBy(r => r.ProductId)
                : rows.OrderBy(r => r.Sku).ThenBy(r => r.ProductId)
        };

        var page = await rows.Skip(query.Skip).Take(query.Take).ToListAsync(ct);

        var productIds = page.Select(r => r.ProductId).ToList();
        var externalRows = productIds.Count == 0
            ? new List<ProductExternalRow>()
            : await _ctx.MarketplaceSkus.AsNoTracking()
                .Where(m => productIds.Contains(m.ProductId))
                .OrderBy(m => m.ProductId).ThenBy(m => m.Id)
                .Select(m => new ProductExternalRow
                {
                    ProductId = m.ProductId,
                    Marketplace = m.Marketplace,
                    ExternalSku = m.ExternalSku
                })
                .ToListAsync(ct);

        var externalLookup = externalRows
            .GroupBy(x => x.ProductId)
            .ToDictionary(
                g => g.Key,
                g => g.Select(x => $"{MarketplaceLabel(x.Marketplace)}: {x.ExternalSku}").ToList());

        var items = page.Select(row => new ProductSearchItem
        {
            ProductId = row.ProductId,
            Sku = row.Sku,
            Name = row.Name,
            UnitId = row.UnitId,
            UnitShortName = row.UnitShortName,
            VatRate = row.VatRate,
            StockAtWarehouse = row.StockAtWarehouse is double stock ? Math.Round((decimal)stock, 3) : null,
            LastPurchasePrice = row.LastPurchasePrice,
            IsActive = row.IsActive,
            Barcode = row.Barcode,
            MarketplaceSkus = externalLookup.TryGetValue(row.ProductId, out var skus) ? skus : new List<string>()
        }).ToList();

        return new ProductSearchResult
        {
            Items = items,
            TotalCount = totalCount,
            HasMore = query.Skip + items.Count < totalCount
        };
    }

    private IQueryable<ProductSearchRow> ProjectRows(
        IQueryable<Product> products, int? warehouseId, string rawLower, string normQuery, bool hasText)
    {
        if (warehouseId is int wid)
        {
            return products.Select(p => new ProductSearchRow
            {
                ProductId = p.Id,
                Sku = p.Sku,
                Name = p.Name,
                UnitId = p.UnitId,
                UnitShortName = p.Unit != null ? p.Unit.ShortName : string.Empty,
                VatRate = p.VatRate,
                StockAtWarehouse = _ctx.StockMovements
                    .Where(m => m.ProductId == p.Id && m.WarehouseId == wid)
                    .Sum(m => (double)m.Quantity),
                LastPurchasePrice = _ctx.ReceiptLines
                    .Join(_ctx.Receipts, l => l.ReceiptId, r => r.Id,
                        (l, r) => new { l.ProductId, l.Price, l.Id, r.DocDate, r.Status, r.ReversedAt })
                    .Where(x => x.ProductId == p.Id &&
                                x.Status == DocumentStatus.Posted &&
                                x.ReversedAt == null)
                    .OrderByDescending(x => x.DocDate)
                    .ThenByDescending(x => x.Id)
                    .Select(x => (decimal?)x.Price)
                    .FirstOrDefault(),
                IsActive = p.IsActive,
                Barcode = p.Barcode,
                Relevance = !hasText
                    ? 0
                    : (p.Sku.ToLower() == rawLower ||
                       (p.Barcode != null && p.Barcode.ToLower() == rawLower))
                        ? 0
                        : p.SearchText.StartsWith(normQuery)
                            ? 1
                            : p.SearchText.Contains(normQuery)
                                ? 2
                                : 3
            });
        }

        return products.Select(p => new ProductSearchRow
        {
            ProductId = p.Id,
            Sku = p.Sku,
            Name = p.Name,
            UnitId = p.UnitId,
            UnitShortName = p.Unit != null ? p.Unit.ShortName : string.Empty,
            VatRate = p.VatRate,
            StockAtWarehouse = null,
            LastPurchasePrice = _ctx.ReceiptLines
                .Join(_ctx.Receipts, l => l.ReceiptId, r => r.Id,
                    (l, r) => new { l.ProductId, l.Price, l.Id, r.DocDate, r.Status, r.ReversedAt })
                .Where(x => x.ProductId == p.Id &&
                            x.Status == DocumentStatus.Posted &&
                            x.ReversedAt == null)
                .OrderByDescending(x => x.DocDate)
                .ThenByDescending(x => x.Id)
                .Select(x => (decimal?)x.Price)
                .FirstOrDefault(),
            IsActive = p.IsActive,
            Barcode = p.Barcode,
            Relevance = !hasText
                ? 0
                : (p.Sku.ToLower() == rawLower ||
                   (p.Barcode != null && p.Barcode.ToLower() == rawLower))
                    ? 0
                    : p.SearchText.StartsWith(normQuery)
                        ? 1
                        : p.SearchText.Contains(normQuery)
                            ? 2
                            : 3
        });
    }

    private static string MarketplaceLabel(Marketplace marketplace) => marketplace switch
    {
        Marketplace.Ozon => "Ozon",
        Marketplace.Wildberries => "WB",
        Marketplace.Other => "Другое",
        _ => marketplace.ToString()
    };
}

// --------------------------------------------------------------------- Документы

internal sealed class ReceiptRepository : IReceiptRepository
{
    private readonly WmsDbContext _ctx;
    public ReceiptRepository(WmsDbContext ctx) => _ctx = ctx;

    public Task<List<Receipt>> GetAllAsync(CancellationToken ct = default) =>
        _ctx.Receipts.AsNoTracking().Include(d => d.Lines).ToListAsync(ct);

    public Task<Receipt?> GetByIdAsync(int id, CancellationToken ct = default) =>
        _ctx.Receipts.Include(d => d.Lines).FirstOrDefaultAsync(d => d.Id == id, ct);

    public Task<List<string>> GetNumbersAsync(CancellationToken ct = default) =>
        _ctx.Receipts.AsNoTracking().Select(d => d.Number).ToListAsync(ct);

    public Task<bool> IsNumberTakenAsync(string number, int? excludeId, CancellationToken ct = default) =>
        _ctx.Receipts.AnyAsync(d => d.Number == number && (excludeId == null || d.Id != excludeId.Value), ct);

    public void Add(Receipt document) => _ctx.Receipts.Add(document);
    public void Remove(Receipt document) => _ctx.Receipts.Remove(document);
}

internal sealed class SaleRepository : ISaleRepository
{
    private readonly WmsDbContext _ctx;
    public SaleRepository(WmsDbContext ctx) => _ctx = ctx;

    public Task<List<Sale>> GetAllAsync(CancellationToken ct = default) =>
        _ctx.Sales.AsNoTracking().Include(d => d.Lines).ToListAsync(ct);

    public Task<Sale?> GetByIdAsync(int id, CancellationToken ct = default) =>
        _ctx.Sales.Include(d => d.Lines).FirstOrDefaultAsync(d => d.Id == id, ct);

    public Task<List<string>> GetNumbersAsync(CancellationToken ct = default) =>
        _ctx.Sales.AsNoTracking().Select(d => d.Number).ToListAsync(ct);

    public Task<bool> IsNumberTakenAsync(string number, int? excludeId, CancellationToken ct = default) =>
        _ctx.Sales.AnyAsync(d => d.Number == number && (excludeId == null || d.Id != excludeId.Value), ct);

    public Task<bool> IsExternalOrderTakenAsync(
        Marketplace marketplace, string externalOrderId, int? excludeSaleId, CancellationToken ct = default) =>
        _ctx.SaleLines.AnyAsync(l =>
            l.Marketplace == marketplace &&
            l.ExternalOrderId == externalOrderId &&
            (excludeSaleId == null || l.SaleId != excludeSaleId.Value), ct);

    public void Add(Sale document) => _ctx.Sales.Add(document);
    public void Remove(Sale document) => _ctx.Sales.Remove(document);
}

internal sealed class IssueRepository : IIssueRepository
{
    private readonly WmsDbContext _ctx;
    public IssueRepository(WmsDbContext ctx) => _ctx = ctx;

    public Task<List<Issue>> GetAllAsync(CancellationToken ct = default) =>
        _ctx.Issues.AsNoTracking().Include(d => d.Lines).ToListAsync(ct);

    public Task<Issue?> GetByIdAsync(int id, CancellationToken ct = default) =>
        _ctx.Issues.Include(d => d.Lines).FirstOrDefaultAsync(d => d.Id == id, ct);

    public Task<List<string>> GetNumbersAsync(CancellationToken ct = default) =>
        _ctx.Issues.AsNoTracking().Select(d => d.Number).ToListAsync(ct);

    public Task<bool> IsNumberTakenAsync(string number, int? excludeId, CancellationToken ct = default) =>
        _ctx.Issues.AnyAsync(d => d.Number == number && (excludeId == null || d.Id != excludeId.Value), ct);

    public void Add(Issue document) => _ctx.Issues.Add(document);
    public void Remove(Issue document) => _ctx.Issues.Remove(document);
}

internal sealed class CapitalizationRepository : ICapitalizationRepository
{
    private readonly WmsDbContext _ctx;
    public CapitalizationRepository(WmsDbContext ctx) => _ctx = ctx;

    public Task<List<Capitalization>> GetAllAsync(CancellationToken ct = default) =>
        _ctx.Capitalizations.AsNoTracking().Include(d => d.Lines).ToListAsync(ct);

    public Task<Capitalization?> GetByIdAsync(int id, CancellationToken ct = default) =>
        _ctx.Capitalizations.Include(d => d.Lines).FirstOrDefaultAsync(d => d.Id == id, ct);

    public Task<List<string>> GetNumbersAsync(CancellationToken ct = default) =>
        _ctx.Capitalizations.AsNoTracking().Select(d => d.Number).ToListAsync(ct);

    public Task<bool> IsNumberTakenAsync(string number, int? excludeId, CancellationToken ct = default) =>
        _ctx.Capitalizations.AnyAsync(d => d.Number == number && (excludeId == null || d.Id != excludeId.Value), ct);

    public void Add(Capitalization document) => _ctx.Capitalizations.Add(document);
    public void Remove(Capitalization document) => _ctx.Capitalizations.Remove(document);
}

internal sealed class WriteOffRepository : IWriteOffRepository
{
    private readonly WmsDbContext _ctx;
    public WriteOffRepository(WmsDbContext ctx) => _ctx = ctx;

    public Task<List<WriteOff>> GetAllAsync(CancellationToken ct = default) =>
        _ctx.WriteOffs.AsNoTracking().Include(d => d.Lines).ToListAsync(ct);

    public Task<WriteOff?> GetByIdAsync(int id, CancellationToken ct = default) =>
        _ctx.WriteOffs.Include(d => d.Lines).FirstOrDefaultAsync(d => d.Id == id, ct);

    public Task<List<string>> GetNumbersAsync(CancellationToken ct = default) =>
        _ctx.WriteOffs.AsNoTracking().Select(d => d.Number).ToListAsync(ct);

    public Task<bool> IsNumberTakenAsync(string number, int? excludeId, CancellationToken ct = default) =>
        _ctx.WriteOffs.AnyAsync(d => d.Number == number && (excludeId == null || d.Id != excludeId.Value), ct);

    public void Add(WriteOff document) => _ctx.WriteOffs.Add(document);
    public void Remove(WriteOff document) => _ctx.WriteOffs.Remove(document);
}

internal sealed class TransferRepository : ITransferRepository
{
    private readonly WmsDbContext _ctx;
    public TransferRepository(WmsDbContext ctx) => _ctx = ctx;

    public Task<List<Transfer>> GetAllAsync(CancellationToken ct = default) =>
        _ctx.Transfers.AsNoTracking().Include(d => d.Lines).ToListAsync(ct);

    public Task<Transfer?> GetByIdAsync(int id, CancellationToken ct = default) =>
        _ctx.Transfers.Include(d => d.Lines).FirstOrDefaultAsync(d => d.Id == id, ct);

    public Task<List<string>> GetNumbersAsync(CancellationToken ct = default) =>
        _ctx.Transfers.AsNoTracking().Select(d => d.Number).ToListAsync(ct);

    public Task<bool> IsNumberTakenAsync(string number, int? excludeId, CancellationToken ct = default) =>
        _ctx.Transfers.AnyAsync(d => d.Number == number && (excludeId == null || d.Id != excludeId.Value), ct);

    public void Add(Transfer document) => _ctx.Transfers.Add(document);
    public void Remove(Transfer document) => _ctx.Transfers.Remove(document);
}

// --------------------------------------------------------------------- Регистр, партии

internal sealed class StockMovementRepository : IStockMovementRepository
{
    private readonly WmsDbContext _ctx;
    public StockMovementRepository(WmsDbContext ctx) => _ctx = ctx;

    public void Add(StockMovement movement) => _ctx.StockMovements.Add(movement);
    public void AddRange(IEnumerable<StockMovement> movements) => _ctx.StockMovements.AddRange(movements);

    public Task<List<StockMovement>> ListAsync(StockMovementFilter filter, CancellationToken ct = default)
    {
        IQueryable<StockMovement> query = _ctx.StockMovements.AsNoTracking().Include(m => m.Consumptions);

        if (filter.From is DateOnly from) query = query.Where(m => m.DocDate >= from);
        if (filter.To is DateOnly to) query = query.Where(m => m.DocDate <= to);
        if (filter.WarehouseId is int warehouseId) query = query.Where(m => m.WarehouseId == warehouseId);
        if (filter.ProductId is int productId) query = query.Where(m => m.ProductId == productId);
        if (filter.DocType is DocumentType docType) query = query.Where(m => m.DocType == docType);
        if (filter.DocumentId is int documentId) query = query.Where(m => m.DocumentId == documentId);
        if (filter.DocLineId is int docLineId) query = query.Where(m => m.DocLineId == docLineId);
        if (filter.LotId is int lotId) query = query.Where(m => m.LotId == lotId);

        return query.OrderBy(m => m.DocDate).ThenBy(m => m.Id).ToListAsync(ct);
    }

    public Task<List<StockMovement>> ListByDocumentAsync(
        DocumentType docType, int documentId, CancellationToken ct = default) =>
        _ctx.StockMovements.AsNoTracking()
            .Include(m => m.Consumptions)
            .Where(m => m.DocType == docType && m.DocumentId == documentId)
            .OrderBy(m => m.Id)
            .ToListAsync(ct);

    public async Task<List<StockMovement>> ListByIdsAsync(
        IReadOnlyCollection<int> ids, CancellationToken ct = default)
    {
        if (ids.Count == 0)
            return new List<StockMovement>();

        return await _ctx.StockMovements.AsNoTracking()
            .Include(m => m.Consumptions)
            .Where(m => ids.Contains(m.Id))
            .OrderBy(m => m.Id)
            .ToListAsync(ct);
    }
}

internal sealed class LotRepository : ILotRepository
{
    private readonly WmsDbContext _ctx;
    public LotRepository(WmsDbContext ctx) => _ctx = ctx;

    public void Add(Lot lot) => _ctx.Lots.Add(lot);

    public Task<Lot?> GetByIdAsync(int id, CancellationToken ct = default) =>
        _ctx.Lots.AsNoTracking().FirstOrDefaultAsync(l => l.Id == id, ct);

    public Task<List<Lot>> GetAllAsync(CancellationToken ct = default) =>
        _ctx.Lots.AsNoTracking().OrderBy(l => l.Id).ToListAsync(ct);

    public async Task<List<LotBalance>> GetBalancesAsync(
        int? warehouseId = null, int? productId = null, int? lotId = null, CancellationToken ct = default)
    {
        IQueryable<Lot> query = _ctx.Lots.AsNoTracking();
        if (warehouseId is int wid) query = query.Where(l => l.WarehouseId == wid);
        if (productId is int pid) query = query.Where(l => l.ProductId == pid);
        if (lotId is int lid) query = query.Where(l => l.Id == lid);

        var lots = await query.OrderBy(l => l.DocDate).ThenBy(l => l.Id).ToListAsync(ct);
        if (lots.Count == 0)
            return new List<LotBalance>();

        var lotIds = lots.Select(l => l.Id).ToList();

        // Агрегаты по decimal считаем в памяти: SQLite не поддерживает SUM(decimal) на стороне БД.
        var directRows = await _ctx.StockMovements.AsNoTracking()
            .Where(m => m.LotId != null && lotIds.Contains(m.LotId.Value))
            .Select(m => new { LotId = m.LotId!.Value, m.Quantity, m.Amount })
            .ToListAsync(ct);

        var consumptionRows = await (
                from c in _ctx.LotConsumptions.AsNoTracking()
                join m in _ctx.StockMovements.AsNoTracking() on c.MovementId equals m.Id
                where lotIds.Contains(c.LotId)
                select new
                {
                    c.LotId,
                    c.Quantity,
                    c.Amount,
                    IsReversal = m.ReversalOfMovementId != null
                })
            .ToListAsync(ct);

        var directByLot = directRows
            .GroupBy(x => x.LotId)
            .ToDictionary(g => g.Key, g => (Quantity: g.Sum(x => x.Quantity), Amount: g.Sum(x => x.Amount)));

        var consumedByLot = consumptionRows
            .GroupBy(x => x.LotId)
            .ToDictionary(g => g.Key, g => (
                Quantity: g.Where(x => !x.IsReversal).Sum(x => x.Quantity) -
                          g.Where(x => x.IsReversal).Sum(x => x.Quantity),
                Amount: g.Where(x => !x.IsReversal).Sum(x => x.Amount) -
                        g.Where(x => x.IsReversal).Sum(x => x.Amount)));

        var result = new List<LotBalance>(lots.Count);
        foreach (var lot in lots)
        {
            var direct = directByLot.GetValueOrDefault(lot.Id);
            var consumed = consumedByLot.GetValueOrDefault(lot.Id);

            result.Add(new LotBalance(
                lot,
                direct.Quantity - consumed.Quantity,
                direct.Amount - consumed.Amount,
                direct.Quantity,
                direct.Amount,
                consumed.Quantity,
                consumed.Amount));
        }

        return result;
    }
}

internal sealed class LotConsumptionRepository : ILotConsumptionRepository
{
    private readonly WmsDbContext _ctx;
    public LotConsumptionRepository(WmsDbContext ctx) => _ctx = ctx;

    public void AddRange(IEnumerable<LotConsumption> items) => _ctx.LotConsumptions.AddRange(items);

    public Task<List<LotConsumption>> ListByLotAsync(int lotId, CancellationToken ct = default) =>
        _ctx.LotConsumptions.AsNoTracking().Where(c => c.LotId == lotId).OrderBy(c => c.Id).ToListAsync(ct);
}

internal sealed class TransitItemRepository : ITransitItemRepository
{
    private readonly WmsDbContext _ctx;
    public TransitItemRepository(WmsDbContext ctx) => _ctx = ctx;

    public void Add(TransitItem item) => _ctx.TransitItems.Add(item);
    public void AddRange(IEnumerable<TransitItem> items) => _ctx.TransitItems.AddRange(items);

    public Task<TransitItem?> GetByIdAsync(int id, CancellationToken ct = default) =>
        _ctx.TransitItems.FirstOrDefaultAsync(x => x.Id == id, ct);

    public Task<List<TransitItem>> ListByReceiptAsync(int receiptId, CancellationToken ct = default) =>
        _ctx.TransitItems.Where(x => x.ReceiptId == receiptId).OrderBy(x => x.Id).ToListAsync(ct);

    public Task<List<TransitItem>> ListAsync(
        TransitStatus? status = null,
        int? productId = null,
        int? warehouseId = null,
        CancellationToken ct = default)
    {
        IQueryable<TransitItem> query = _ctx.TransitItems.AsNoTracking();
        if (status is TransitStatus s) query = query.Where(x => x.Status == s);
        if (productId is int pid) query = query.Where(x => x.ProductId == pid);
        if (warehouseId is int wid) query = query.Where(x => x.WarehouseId == wid);
        return query.OrderBy(x => x.ExpectedDeliveryDate).ThenBy(x => x.Id).ToListAsync(ct);
    }
}


// --------------------------------------------------------------------- Затраты

internal sealed class ExpenseKindRepository : IExpenseKindRepository
{
    private readonly WmsDbContext _ctx;
    public ExpenseKindRepository(WmsDbContext ctx) => _ctx = ctx;

    public Task<List<ExpenseKind>> GetAllAsync(CancellationToken ct = default) =>
        _ctx.ExpenseKinds.AsNoTracking().OrderBy(k => k.SortOrder).ThenBy(k => k.Id).ToListAsync(ct);

    public Task<ExpenseKind?> GetByIdAsync(int id, CancellationToken ct = default) =>
        _ctx.ExpenseKinds.FirstOrDefaultAsync(k => k.Id == id, ct);

    public Task<ExpenseKind?> GetByCodeAsync(string code, CancellationToken ct = default) =>
        _ctx.ExpenseKinds.FirstOrDefaultAsync(k => k.Code == code, ct);

    public void Add(ExpenseKind kind) => _ctx.ExpenseKinds.Add(kind);
}

internal sealed class ExpenseEntryRepository : IExpenseEntryRepository
{
    private readonly WmsDbContext _ctx;
    public ExpenseEntryRepository(WmsDbContext ctx) => _ctx = ctx;

    public void Add(ExpenseEntry entry) => _ctx.ExpenseEntries.Add(entry);

    public Task<ExpenseEntry?> GetByIdAsync(int id, CancellationToken ct = default) =>
        _ctx.ExpenseEntries.FirstOrDefaultAsync(e => e.Id == id, ct);

    public Task<List<ExpenseEntry>> GetAllAsync(CancellationToken ct = default) =>
        _ctx.ExpenseEntries.AsNoTracking().Include(e => e.Kind).OrderBy(e => e.ExpenseDate).ThenBy(e => e.Id).ToListAsync(ct);

    public Task<List<ExpenseEntry>> ListBySaleAsync(int saleId, CancellationToken ct = default) =>
        _ctx.ExpenseEntries.Include(e => e.Kind)
            .Where(e => e.SaleId == saleId)
            .OrderBy(e => e.Id)
            .ToListAsync(ct);

    public Task<bool> IsExternalKeyTakenAsync(
        string externalKey, Marketplace? marketplace, int? excludeId = null, CancellationToken ct = default) =>
        _ctx.ExpenseEntries.AnyAsync(e =>
            e.ExternalKey == externalKey &&
            (marketplace == null ? e.Marketplace == null : e.Marketplace == marketplace) &&
            (excludeId == null || e.Id != excludeId.Value), ct);
}
