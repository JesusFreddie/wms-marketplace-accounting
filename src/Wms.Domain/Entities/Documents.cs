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

    public List<ReceiptLine> Lines { get; set; } = new();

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
