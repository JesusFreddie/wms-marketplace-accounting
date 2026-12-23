using Wms.Domain.Enums;

namespace Wms.Domain.Entities;

/// <summary>Общие поля шапки документа.</summary>
public interface IDocument
{
    int Id { get; set; }
    string Number { get; set; }
    DateOnly DocDate { get; set; }
    int WarehouseId { get; set; }
    DocumentStatus Status { get; set; }
    string? Comment { get; set; }
    DateTimeOffset CreatedAt { get; set; }
    DateTimeOffset? PostedAt { get; set; }

    /// <summary>Момент сторнирования. Статус остаётся Posted, но документ считается отменённым.</summary>
    DateTimeOffset? ReversedAt { get; set; }

    DocumentType DocType { get; }
    decimal TotalAmount { get; }
}

/// <summary>Общие поля строки документа.</summary>
public interface IDocumentLine
{
    int Id { get; set; }
    int ProductId { get; set; }
    decimal Quantity { get; set; }
    int UnitId { get; set; }
    decimal Price { get; set; }
    decimal Amount { get; set; }
    decimal ConversionFactor { get; set; }
    int? LotId { get; set; }
}

public class Receipt : IDocument
{
    public int Id { get; set; }
    public string Number { get; set; } = string.Empty;
    public DateOnly DocDate { get; set; }
    public int WarehouseId { get; set; }
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft;
    public string? Comment { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? PostedAt { get; set; }
    public DateTimeOffset? ReversedAt { get; set; }

    /// <summary>Обычный приход создаёт партии и движения; приход «в пути» — строки TransitItem.</summary>
    public ReceiptKind Kind { get; set; } = ReceiptKind.Regular;

    /// <summary>Ожидаемая дата поставки, обязательна только для прихода «в пути».</summary>
    public DateOnly? ExpectedDeliveryDate { get; set; }

    /// <summary>Фактическая дата поступления (проставляется при оприходовании товара в пути).</summary>
    public DateOnly? ArrivedAt { get; set; }

    public List<ReceiptLine> Lines { get; set; } = new();
    public List<TransitItem> TransitItems { get; set; } = new();

    public DocumentType DocType => DocumentType.Receipt;
    public decimal TotalAmount => Lines.Sum(l => l.Amount);
}

public class ReceiptLine : IDocumentLine
{
    public int Id { get; set; }
    public int ReceiptId { get; set; }
    public int ProductId { get; set; }
    public decimal Quantity { get; set; }
    public int UnitId { get; set; }
    public decimal Price { get; set; }
    public decimal Amount { get; set; }
    public decimal ConversionFactor { get; set; } = 1m;
    public int? LotId { get; set; }
}

public class Sale : IDocument
{
    public int Id { get; set; }
    public string Number { get; set; } = string.Empty;
    public DateOnly DocDate { get; set; }
    public int WarehouseId { get; set; }
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft;
    public string? Comment { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? PostedAt { get; set; }
    public DateTimeOffset? ReversedAt { get; set; }

    /// <summary>Площадка документа (используется для удержаний и разреза по маркетплейсам).</summary>
    public Marketplace? Marketplace { get; set; }

    /// <summary>Внешний номер заказа площадки на уровне документа.</summary>
    public string? ExternalOrderId { get; set; }

    /// <summary>Удержание площадки: комиссия, ₽. Распределяется на строки по выручке.</summary>
    public decimal? CommissionAmount { get; set; }

    /// <summary>Удержание площадки: логистика, ₽. Распределяется на строки по выручке.</summary>
    public decimal? LogisticsAmount { get; set; }

    public List<SaleLine> Lines { get; set; } = new();

    public DocumentType DocType => DocumentType.Sale;
    public decimal TotalAmount => Lines.Sum(l => l.Amount);
}

public class SaleLine : IDocumentLine
{
    public int Id { get; set; }
    public int SaleId { get; set; }
    public int ProductId { get; set; }
    public decimal Quantity { get; set; }
    public int UnitId { get; set; }
    public decimal Price { get; set; }
    public decimal Amount { get; set; }
    public decimal ConversionFactor { get; set; } = 1m;
    public int? LotId { get; set; }

    /// <summary>Площадка и внешний номер заказа — пара для идемпотентности импорта продаж.</summary>
    public Marketplace? Marketplace { get; set; }
    public string? ExternalOrderId { get; set; }
}

public class Issue : IDocument
{
    public int Id { get; set; }
    public string Number { get; set; } = string.Empty;
    public DateOnly DocDate { get; set; }
    public int WarehouseId { get; set; }
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft;
    public string? Comment { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? PostedAt { get; set; }
    public DateTimeOffset? ReversedAt { get; set; }

    public List<IssueLine> Lines { get; set; } = new();

    public DocumentType DocType => DocumentType.Issue;
    public decimal TotalAmount => Lines.Sum(l => l.Amount);
}

public class IssueLine : IDocumentLine
{
    public int Id { get; set; }
    public int IssueId { get; set; }
    public int ProductId { get; set; }
    public decimal Quantity { get; set; }
    public int UnitId { get; set; }
    public decimal Price { get; set; }
    public decimal Amount { get; set; }
    public decimal ConversionFactor { get; set; } = 1m;
    public int? LotId { get; set; }
}

public class Capitalization : IDocument
{
    public int Id { get; set; }
    public string Number { get; set; } = string.Empty;
    public DateOnly DocDate { get; set; }
    public int WarehouseId { get; set; }
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft;
    public string? Comment { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? PostedAt { get; set; }
    public DateTimeOffset? ReversedAt { get; set; }

    public List<CapitalizationLine> Lines { get; set; } = new();

    public DocumentType DocType => DocumentType.Capitalization;
    public decimal TotalAmount => Lines.Sum(l => l.Amount);
}

public class CapitalizationLine : IDocumentLine
{
    public int Id { get; set; }
    public int CapitalizationId { get; set; }
    public int ProductId { get; set; }
    public decimal Quantity { get; set; }
    public int UnitId { get; set; }
    public decimal Price { get; set; }
    public decimal Amount { get; set; }
    public decimal ConversionFactor { get; set; } = 1m;
    public int? LotId { get; set; }

    /// <summary>Если true — количество возвращается в исходную партию LotId, иначе создаётся новая партия по цене Price.</summary>
    public bool ReturnToOriginalLot { get; set; }
}

public class WriteOff : IDocument
{
    public int Id { get; set; }
    public string Number { get; set; } = string.Empty;
    public DateOnly DocDate { get; set; }
    public int WarehouseId { get; set; }
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft;
    public string? Comment { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? PostedAt { get; set; }
    public DateTimeOffset? ReversedAt { get; set; }
    public WriteOffReason Reason { get; set; } = WriteOffReason.Shortage;

    public List<WriteOffLine> Lines { get; set; } = new();

    public DocumentType DocType => DocumentType.WriteOff;
    public decimal TotalAmount => Lines.Sum(l => l.Amount);
}

public class WriteOffLine : IDocumentLine
{
    public int Id { get; set; }
    public int WriteOffId { get; set; }
    public int ProductId { get; set; }
    public decimal Quantity { get; set; }
    public int UnitId { get; set; }
    public decimal Price { get; set; }
    public decimal Amount { get; set; }
    public decimal ConversionFactor { get; set; } = 1m;
    public int? LotId { get; set; }
}

/// <summary>Перемещение товара между складами: списание с WarehouseFromId и оприходование на WarehouseToId.</summary>
public class Transfer : IDocument
{
    public int Id { get; set; }
    public string Number { get; set; } = string.Empty;
    public DateOnly DocDate { get; set; }
    public int WarehouseFromId { get; set; }
    public int WarehouseToId { get; set; }
    public int WarehouseId
    {
        get => WarehouseFromId;
        set => WarehouseFromId = value;
    }
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft;
    public string? Comment { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? PostedAt { get; set; }
    public DateTimeOffset? ReversedAt { get; set; }

    public List<TransferLine> Lines { get; set; } = new();

    public DocumentType DocType => DocumentType.Transfer;
    public decimal TotalAmount => Lines.Sum(l => l.Amount);
}

public class TransferLine : IDocumentLine
{
    public int Id { get; set; }
    public int TransferId { get; set; }
    public int ProductId { get; set; }
    public decimal Quantity { get; set; }
    public int UnitId { get; set; }
    public decimal Price { get; set; }
    public decimal Amount { get; set; }
    public decimal ConversionFactor { get; set; } = 1m;
    public int? LotId { get; set; }
}

/// <summary>
/// Регистр товаров в пути: количество, ожидаемое к поставке по строке прихода «в пути».
/// Не участвует в StockMovement, ценообразовании и дашборде до фактического оприходования.
/// </summary>
public class TransitItem
{
    public int Id { get; set; }
    public int ReceiptId { get; set; }
    public int ReceiptLineId { get; set; }
    public int ProductId { get; set; }

    /// <summary>Склад назначения из шапки документа.</summary>
    public int WarehouseId { get; set; }

    public DateOnly DocDate { get; set; }
    public DateOnly ExpectedDeliveryDate { get; set; }

    /// <summary>Количество в единицах хранения (уже с учётом ConversionFactor).</summary>
    public decimal Quantity { get; set; }

    public int UnitId { get; set; }
    public decimal Price { get; set; }
    public decimal Amount { get; set; }

    public TransitStatus Status { get; set; } = TransitStatus.InTransit;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ArrivedAt { get; set; }

    public bool IsOverdue(DateOnly today) =>
        Status == TransitStatus.InTransit && ExpectedDeliveryDate < today;
}
