using Wms.Domain.Enums;

namespace Wms.Application.Models;

/// <summary>Фильтр страницы «В пути». Границы периода по дате поставки включительные.</summary>
public sealed record TransitFilter(
    int? WarehouseId = null,
    bool OnlyOverdue = false,
    DateOnly? ExpectedFrom = null,
    DateOnly? ExpectedTo = null);

/// <summary>Агрегат страницы «В пути»: итоги и строки, агрегированные по товару.</summary>
public sealed class TransitPageData
{
    public List<TransitProductRow> Rows { get; set; } = new();
    public int ProductsCount { get; set; }
    public decimal TotalAmount { get; set; }
    public DateOnly? NearestExpectedDeliveryDate { get; set; }

    /// <summary>Число просроченных товарных позиций (строк таблицы с просрочкой).</summary>
    public int OverdueCount { get; set; }

    /// <summary>Суммарное количество в пути в разбивке по ОКЕИ — единицы не смешиваются.</summary>
    public List<QuantityByUnit> QuantityByUnit { get; set; } = new();
}

/// <summary>Строка страницы «В пути»: один товар, все его активные строки в пути.</summary>
public sealed class TransitProductRow
{
    public int ProductId { get; set; }
    public string Sku { get; set; } = string.Empty;
    public string ProductName { get; set; } = string.Empty;

    public List<int> WarehouseIds { get; set; } = new();
    public List<string> WarehouseNames { get; set; } = new();
    public string WarehouseLabel => string.Join(", ", WarehouseNames);

    public List<QuantityByUnit> QuantityByUnit { get; set; } = new();
    public decimal Amount { get; set; }
    public DateOnly? NearestExpectedDeliveryDate { get; set; }
    public int DocumentsCount { get; set; }
    public bool IsOverdue { get; set; }
    public int OverdueItemsCount { get; set; }
}

/// <summary>Данные боковой панели товара: итого в пути и строки документов.</summary>
public sealed class TransitProductDetails
{
    public int ProductId { get; set; }
    public string Sku { get; set; } = string.Empty;
    public string ProductName { get; set; } = string.Empty;

    /// <summary>Итого в пути — только строки со статусом InTransit.</summary>
    public List<QuantityByUnit> QuantityByUnit { get; set; } = new();
    public decimal TotalAmount { get; set; }
    public bool IsOverdue { get; set; }

    public List<TransitDocumentRow> Documents { get; set; } = new();
}

/// <summary>Строка документа прихода «в пути» в боковой панели товара.</summary>
public sealed class TransitDocumentRow
{
    public int TransitItemId { get; set; }
    public int ReceiptId { get; set; }
    public string ReceiptNumber { get; set; } = string.Empty;
    public DateOnly DocDate { get; set; }
    public DateOnly ExpectedDeliveryDate { get; set; }
    public int WarehouseId { get; set; }
    public string WarehouseName { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public int UnitId { get; set; }
    public string UnitShortName { get; set; } = string.Empty;
    public decimal Price { get; set; }
    public decimal Amount { get; set; }
    public TransitStatus Status { get; set; }
    public bool IsOverdue { get; set; }
    public DateTimeOffset? ArrivedAt { get; set; }
}
