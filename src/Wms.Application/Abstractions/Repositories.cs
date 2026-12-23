using Wms.Domain.Entities;
using Wms.Domain.Enums;
using Wms.Domain.Services;
using Wms.Application.Models;

namespace Wms.Application.Abstractions;

public interface IUnitRepository
{
    Task<List<Unit>> GetAllAsync(CancellationToken ct = default);
    Task<Unit?> GetByIdAsync(int id, CancellationToken ct = default);
    Task<bool> IsOkeiCodeTakenAsync(string okeiCode, int? excludeId, CancellationToken ct = default);
    void Add(Unit unit);
}

public interface IWarehouseRepository
{
    Task<List<Warehouse>> GetAllAsync(CancellationToken ct = default);
    Task<Warehouse?> GetByIdAsync(int id, CancellationToken ct = default);
    Task<bool> IsCodeTakenAsync(string code, int? excludeId, CancellationToken ct = default);
    void Add(Warehouse warehouse);
}

public interface IProductRepository
{
    Task<List<Product>> GetAllAsync(CancellationToken ct = default);
    Task<Product?> GetByIdAsync(int id, CancellationToken ct = default);
    Task<bool> IsSkuTakenAsync(string sku, int? excludeId, CancellationToken ct = default);
    Task<bool> IsBarcodeTakenAsync(string barcode, int? excludeId, CancellationToken ct = default);
    void Add(Product product);
}

public interface IMarketplaceSkuRepository
{
    Task<List<MarketplaceSku>> GetAllAsync(CancellationToken ct = default);
    Task<MarketplaceSku?> GetByIdAsync(int id, CancellationToken ct = default);
    Task<List<MarketplaceSku>> ListByProductAsync(int productId, CancellationToken ct = default);

    Task<bool> IsExternalSkuTakenAsync(
        Marketplace marketplace, string externalSku, int? excludeId, CancellationToken ct = default);

    void Add(MarketplaceSku item);
}

/// <summary>Поиск товаров с фильтрами, ранжированием и пагинацией на стороне БД.</summary>
public interface IProductSearchRepository
{
    Task<ProductSearchResult> SearchAsync(ProductSearchQuery query, CancellationToken ct = default);
}

public interface IReceiptRepository
{
    Task<List<Receipt>> GetAllAsync(CancellationToken ct = default);
    Task<Receipt?> GetByIdAsync(int id, CancellationToken ct = default);
    Task<List<string>> GetNumbersAsync(CancellationToken ct = default);
    Task<bool> IsNumberTakenAsync(string number, int? excludeId, CancellationToken ct = default);
    void Add(Receipt document);
    void Remove(Receipt document);
}

public interface ISaleRepository
{
    Task<List<Sale>> GetAllAsync(CancellationToken ct = default);
    Task<Sale?> GetByIdAsync(int id, CancellationToken ct = default);
    Task<List<string>> GetNumbersAsync(CancellationToken ct = default);
    Task<bool> IsNumberTakenAsync(string number, int? excludeId, CancellationToken ct = default);

    Task<bool> IsExternalOrderTakenAsync(
        Marketplace marketplace, string externalOrderId, int? excludeSaleId, CancellationToken ct = default);

    void Add(Sale document);
    void Remove(Sale document);
}

public interface IIssueRepository
{
    Task<List<Issue>> GetAllAsync(CancellationToken ct = default);
    Task<Issue?> GetByIdAsync(int id, CancellationToken ct = default);
    Task<List<string>> GetNumbersAsync(CancellationToken ct = default);
    Task<bool> IsNumberTakenAsync(string number, int? excludeId, CancellationToken ct = default);
    void Add(Issue document);
    void Remove(Issue document);
}

public interface ICapitalizationRepository
{
    Task<List<Capitalization>> GetAllAsync(CancellationToken ct = default);
    Task<Capitalization?> GetByIdAsync(int id, CancellationToken ct = default);
    Task<List<string>> GetNumbersAsync(CancellationToken ct = default);
    Task<bool> IsNumberTakenAsync(string number, int? excludeId, CancellationToken ct = default);
    void Add(Capitalization document);
    void Remove(Capitalization document);
}

public interface IWriteOffRepository
{
    Task<List<WriteOff>> GetAllAsync(CancellationToken ct = default);
    Task<WriteOff?> GetByIdAsync(int id, CancellationToken ct = default);
    Task<List<string>> GetNumbersAsync(CancellationToken ct = default);
    Task<bool> IsNumberTakenAsync(string number, int? excludeId, CancellationToken ct = default);
    void Add(WriteOff document);
    void Remove(WriteOff document);
}

public interface ITransferRepository
{
    Task<List<Transfer>> GetAllAsync(CancellationToken ct = default);
    Task<Transfer?> GetByIdAsync(int id, CancellationToken ct = default);
    Task<List<string>> GetNumbersAsync(CancellationToken ct = default);
    Task<bool> IsNumberTakenAsync(string number, int? excludeId, CancellationToken ct = default);
    void Add(Transfer document);
    void Remove(Transfer document);
}

/// <summary>Фильтр выборки регистра движений. Все поля необязательны, границы дат включительные.</summary>
public sealed record StockMovementFilter(
    DateOnly? From = null,
    DateOnly? To = null,
    int? WarehouseId = null,
    int? ProductId = null,
    DocumentType? DocType = null,
    int? DocumentId = null,
    int? DocLineId = null,
    int? LotId = null);

public interface IStockMovementRepository
{
    void Add(StockMovement movement);
    void AddRange(IEnumerable<StockMovement> movements);

    Task<List<StockMovement>> ListAsync(StockMovementFilter filter, CancellationToken ct = default);
    Task<List<StockMovement>> ListByDocumentAsync(DocumentType docType, int documentId, CancellationToken ct = default);
    Task<List<StockMovement>> ListByIdsAsync(IReadOnlyCollection<int> ids, CancellationToken ct = default);
}

/// <summary>
/// Расчётный остаток партии. Quantity/Amount — текущий остаток; DirectQuantity/DirectAmount —
/// сумма движений с прямым LotId (создание партии, возвраты в партию, сторно прихода);
/// NetConsumed — нетто списано по партии (исходные списания минус сторно-восстановления).
/// </summary>
public sealed record LotBalance(
    Lot Lot,
    decimal Quantity,
    decimal Amount,
    decimal DirectQuantity,
    decimal DirectAmount,
    decimal NetConsumedQuantity,
    decimal NetConsumedAmount)
{
    /// <summary>Сколько ещё можно вернуть в партию: не больше нетто списанного и без превышения уже возвращённого.</summary>
    public decimal ReturnCapacity =>
        LotValuation.ReturnCapacity(DirectQuantity, Lot.InitialQuantity, NetConsumedQuantity);
}

public interface ILotRepository
{
    void Add(Lot lot);
    Task<Lot?> GetByIdAsync(int id, CancellationToken ct = default);
    Task<List<Lot>> GetAllAsync(CancellationToken ct = default);

    /// <summary>Остатки партий (при необходимости — только по складу/товару/конкретной партии).</summary>
    Task<List<LotBalance>> GetBalancesAsync(
        int? warehouseId = null, int? productId = null, int? lotId = null, CancellationToken ct = default);
}

public interface ITransitItemRepository
{
    void Add(TransitItem item);
    void AddRange(IEnumerable<TransitItem> items);
    Task<TransitItem?> GetByIdAsync(int id, CancellationToken ct = default);
    Task<List<TransitItem>> ListByReceiptAsync(int receiptId, CancellationToken ct = default);
    Task<List<TransitItem>> ListAsync(
        TransitStatus? status = null,
        int? productId = null,
        int? warehouseId = null,
        CancellationToken ct = default);
}

public interface IExpenseKindRepository
{
    Task<List<ExpenseKind>> GetAllAsync(CancellationToken ct = default);
    Task<ExpenseKind?> GetByIdAsync(int id, CancellationToken ct = default);
    Task<ExpenseKind?> GetByCodeAsync(string code, CancellationToken ct = default);
    void Add(ExpenseKind kind);
}

public interface IExpenseEntryRepository
{
    void Add(ExpenseEntry entry);
    Task<ExpenseEntry?> GetByIdAsync(int id, CancellationToken ct = default);
    Task<List<ExpenseEntry>> GetAllAsync(CancellationToken ct = default);
    Task<List<ExpenseEntry>> ListBySaleAsync(int saleId, CancellationToken ct = default);
    Task<bool> IsExternalKeyTakenAsync(
        string externalKey, Marketplace? marketplace, int? excludeId = null, CancellationToken ct = default);
}

public interface ILotConsumptionRepository
{
    void AddRange(IEnumerable<LotConsumption> items);
    Task<List<LotConsumption>> ListByLotAsync(int lotId, CancellationToken ct = default);
}
