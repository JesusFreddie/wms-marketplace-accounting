using Wms.Domain.Enums;

namespace Wms.Domain.Services;

/// <summary>Снимок документа для функционального ядра проведения.</summary>
public sealed record DocumentSnapshot(
    DocumentType Type,
    int Id,
    int WarehouseId,
    DateOnly DocDate,
    WriteOffReason Reason,
    IReadOnlyList<DocumentLineSnapshot> Lines,
    int? WarehouseToId = null,
    ReceiptKind ReceiptKind = ReceiptKind.Regular,
    DateOnly? ExpectedDeliveryDate = null);

/// <summary>Снимок строки документа (объединяет особенности строк всех типов).</summary>
public sealed record DocumentLineSnapshot(
    int Id,
    int ProductId,
    decimal Quantity,
    int UnitId,
    decimal Price,
    decimal Amount,
    decimal ConversionFactor,
    int? LotId,
    Marketplace? Marketplace,
    string? ExternalOrderId,
    bool ReturnToOriginalLot);

/// <summary>Расчётный остаток партии для функционального ядра.</summary>
public sealed record LotStockSnapshot(
    int Id,
    int ProductId,
    int WarehouseId,
    DateOnly DocDate,
    decimal UnitCost,
    decimal InitialQuantity,
    decimal Quantity,
    decimal Amount,
    decimal DirectQuantity,
    decimal NetConsumedQuantity)
{
    public decimal ReturnCapacity => LotValuation.ReturnCapacity(DirectQuantity, InitialQuantity, NetConsumedQuantity);
}

/// <summary>Ссылка на партию: существующая (по Id) или новая (по индексу в плане создания).</summary>
public abstract record LotRef
{
    public sealed record Existing(int Id) : LotRef;

    public sealed record New(int Index) : LotRef;
}

/// <summary>План создания новой партии.</summary>
public sealed record NewLotPlan(
    int ProductId,
    int WarehouseId,
    DateOnly DocDate,
    decimal UnitCost,
    decimal InitialQuantity,
    int? ReceiptLineId,
    int? CapitalizationLineId,
    int? TransferLineId = null);

/// <summary>План разбивки расходного движения по партии.</summary>
public sealed record ConsumptionPlan(int LotId, decimal Quantity, decimal UnitCost, decimal Amount);

/// <summary>План движения регистра.</summary>
public sealed record MovementPlan(
    DocumentType DocType,
    int DocumentId,
    int DocLineId,
    DateOnly DocDate,
    int WarehouseId,
    int ProductId,
    LotRef? Lot,
    decimal Quantity,
    decimal Amount,
    DateTimeOffset CreatedAt,
    int? ReversalOfMovementId,
    IReadOnlyList<ConsumptionPlan> Consumptions);

/// <summary>План обновления строки документа при проведении.</summary>
public sealed record LinePostPlan(
    int LineIndex,
    LotRef? Lot,
    decimal? Price,
    decimal Amount);

/// <summary>План создания строки регистра товаров в пути.</summary>
public sealed record NewTransitItemPlan(
    int ReceiptLineId,
    int ProductId,
    int WarehouseId,
    DateOnly DocDate,
    DateOnly ExpectedDeliveryDate,
    decimal Quantity,
    int UnitId,
    decimal Price,
    decimal Amount);

/// <summary>Полный план проведения документа.</summary>
public sealed record PostingPlan(
    IReadOnlyList<NewLotPlan> NewLots,
    IReadOnlyList<MovementPlan> Movements,
    IReadOnlyList<LinePostPlan> Lines,
    IReadOnlyList<NewTransitItemPlan>? NewTransitItems = null);
