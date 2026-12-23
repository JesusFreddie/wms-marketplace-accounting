using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Wms.Application.Abstractions;
using Wms.Application.Common;
using Wms.Application.Models;
using Wms.Application.Services;
using Wms.Domain.Entities;
using Wms.Domain.Enums;
using Wms.Infrastructure.Persistence;

namespace Wms.Tests;

public sealed class TestClock : IClock
{
    public TestClock(DateTimeOffset? start = null)
    {
        UtcNow = start ?? new DateTimeOffset(2026, 1, 15, 10, 0, 0, TimeSpan.Zero);
    }

    public DateTimeOffset UtcNow { get; set; }
}

/// <summary>Тестовое окружение: SQLite in-memory, реальные сервисы и репозитории.</summary>
public sealed class WmsTestHost : IAsyncDisposable
{
    private readonly SqliteConnection _connection;

    public WmsTestHost()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<WmsDbContext>()
            .UseSqlite(_connection)
            .Options;

        using (var db = new WmsDbContext(options))
            db.Database.EnsureCreated();

        UowFactory = WmsUnitOfWorkFactory.FromOptions(options);
        Clock = new TestClock();
        Catalog = new CatalogService(UowFactory);
        ProductSearch = new ProductSearchService(UowFactory);
        Documents = new DocumentService(UowFactory, Clock);
        Posting = new DocumentPostingService(UowFactory, Clock);
        Queries = new DocumentQueryService(UowFactory);
        Reports = new ReportService(UowFactory, ProductSearch);
        Transit = new TransitService(UowFactory, Clock);
        Expenses = new ExpenseService(UowFactory, Clock);
    }

    public IWmsUnitOfWorkFactory UowFactory { get; }
    public TestClock Clock { get; }
    public CatalogService Catalog { get; }
    public ProductSearchService ProductSearch { get; }
    public DocumentService Documents { get; }
    public DocumentPostingService Posting { get; }
    public DocumentQueryService Queries { get; }
    public ReportService Reports { get; }
    public TransitService Transit { get; }
    public ExpenseService Expenses { get; }

    public int UnitSh { get; private set; }
    public int UnitKg { get; private set; }
    public int WarehouseMain { get; private set; }
    public int WarehouseFbo { get; private set; }
    public int ProductOne { get; private set; }
    public int ProductTwo { get; private set; }

    public async Task InitializeAsync()
    {
        UnitSh = Ok(await Catalog.SaveUnitAsync(new UnitInput
        {
            OkeiCode = "796", Name = "Штука", ShortName = "шт", AllowsFractional = false
        }));
        UnitKg = Ok(await Catalog.SaveUnitAsync(new UnitInput
        {
            OkeiCode = "166", Name = "Килограмм", ShortName = "кг", AllowsFractional = true
        }));
        WarehouseMain = Ok(await Catalog.SaveWarehouseAsync(new WarehouseInput
        {
            Code = "MAIN", Name = "Основной склад", Kind = WarehouseKind.Own
        }));
        WarehouseFbo = Ok(await Catalog.SaveWarehouseAsync(new WarehouseInput
        {
            Code = "FBO", Name = "ФБО склад", Kind = WarehouseKind.Fbo
        }));
        ProductOne = Ok(await Catalog.SaveProductAsync(new ProductInput
        {
            Sku = "SKU-001", Name = "Товар А", UnitId = UnitSh, VatRate = 20m
        }));
        ProductTwo = Ok(await Catalog.SaveProductAsync(new ProductInput
        {
            Sku = "SKU-002", Name = "Кофе", UnitId = UnitKg, VatRate = 10m
        }));
    }

    public async Task<int> AddProductAsync(
        string sku, string name, int unitId, decimal vat = 20m,
        string? barcode = null, bool isActive = true)
    {
        return Ok(await Catalog.SaveProductAsync(new ProductInput
        {
            Sku = sku, Name = name, UnitId = unitId, VatRate = vat,
            Barcode = barcode, IsActive = isActive
        }));
    }

    public static DocumentLineInput L(
        int productId,
        decimal quantity,
        decimal price = 0m,
        decimal factor = 1m,
        int? lotId = null,
        Marketplace? marketplace = null,
        string? externalOrderId = null,
        bool returnToOriginalLot = false) => new()
    {
        ProductId = productId,
        Quantity = quantity,
        Price = price,
        ConversionFactor = factor,
        LotId = lotId,
        Marketplace = marketplace,
        ExternalOrderId = externalOrderId,
        ReturnToOriginalLot = returnToOriginalLot
    };

    public static DateOnly D(int day) => new(2026, 1, day);

    public async Task<int> CreateDraftAsync(
        DocumentType type, DateOnly date, int warehouseId, params DocumentLineInput[] lines)
    {
        var input = new DocumentInput
        {
            DocDate = date,
            WarehouseId = warehouseId,
            Lines = lines.ToList()
        };
        if (type == DocumentType.WriteOff)
            input.WriteOffReason = WriteOffReason.Damage;

        var result = await Documents.SaveDraftAsync(type, null, input);
        Assert.True(result.IsSuccess, result.Error);
        return result.Value;
    }

    public async Task<int> CreateAndPostAsync(
        DocumentType type, DateOnly date, int warehouseId, params DocumentLineInput[] lines)
    {
        var id = await CreateDraftAsync(type, date, warehouseId, lines);
        var post = await Posting.PostAsync(type, id);
        Assert.True(post.IsSuccess, post.Error);
        return id;
    }

    public Task<int> ReceiptAsync(DateOnly date, params DocumentLineInput[] lines) =>
        CreateAndPostAsync(DocumentType.Receipt, date, WarehouseMain, lines);

    public Task<int> ReceiptAsync(DateOnly date, int warehouseId, params DocumentLineInput[] lines) =>
        CreateAndPostAsync(DocumentType.Receipt, date, warehouseId, lines);

    public Task<int> SaleAsync(DateOnly date, params DocumentLineInput[] lines) =>
        CreateAndPostAsync(DocumentType.Sale, date, WarehouseMain, lines);

    public Task<int> SaleAsync(DateOnly date, int warehouseId, params DocumentLineInput[] lines) =>
        CreateAndPostAsync(DocumentType.Sale, date, warehouseId, lines);

    public Task<int> IssueAsync(DateOnly date, params DocumentLineInput[] lines) =>
        CreateAndPostAsync(DocumentType.Issue, date, WarehouseMain, lines);

    public Task<int> CapitalizationAsync(DateOnly date, params DocumentLineInput[] lines) =>
        CreateAndPostAsync(DocumentType.Capitalization, date, WarehouseMain, lines);

    public async Task<int> WriteOffAsync(DateOnly date, params DocumentLineInput[] lines)
    {
        var id = await CreateAndPostAsync(DocumentType.WriteOff, date, WarehouseMain, lines);
        return id;
    }

    public async Task<List<LotBalance>> BalancesAsync(int productId, int? warehouseId = null, int? lotId = null)
    {
        await using var uow = UowFactory.Create();
        return await uow.Lots.GetBalancesAsync(warehouseId ?? WarehouseMain, productId, lotId);
    }

    public async Task<List<StockMovement>> MovementsAsync(
        DocumentType? type = null, int? documentId = null, int? productId = null, int? warehouseId = null)
    {
        await using var uow = UowFactory.Create();
        return await uow.Movements.ListAsync(new StockMovementFilter(
            WarehouseId: warehouseId, ProductId: productId, DocType: type, DocumentId: documentId));
    }

    public async Task<DashboardData> DashboardAsync(
        DateOnly from, DateOnly to, int? warehouseId = null) =>
        await Reports.GetDashboardAsync(from, to, warehouseId);

    public async Task<DrilldownResult> DrillAsync(
        string metric, DateOnly from, DateOnly to, int? warehouseId = null) =>
        await Reports.GetDrilldownAsync(metric, from, to, warehouseId);

    public static T Ok<T>(Result<T> result)
    {
        Assert.True(result.IsSuccess, result.Error);
        return result.Value!;
    }

    public async ValueTask DisposeAsync()
    {
        await _connection.DisposeAsync();
    }
}
