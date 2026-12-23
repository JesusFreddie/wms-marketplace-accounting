using Wms.Domain.Enums;

namespace Wms.Application.Models;

/// <summary>Порядок выдачи результатов поиска товаров.</summary>
public enum ProductSearchSort
{
    Relevance = 0,
    Sku = 1,
    Name = 2,
    StockDesc = 3
}

/// <summary>Запрос поиска товаров для панели выбора.</summary>
public sealed class ProductSearchQuery
{
    private string? _text;

    /// <summary>Поисковый текст до 200 символов. Пустой — все товары с учётом фильтров.</summary>
    public string? Text
    {
        get => _text;
        set => _text = value is { Length: > 200 } ? value[..200] : value;
    }

    /// <summary>Склад для расчёта остатка и фильтра OnlyInStock.</summary>
    public int? WarehouseId { get; set; }

    /// <summary>Только позиции с остатком &gt; 0 на выбранном складе.</summary>
    public bool OnlyInStock { get; set; }

    /// <summary>Показывать архивные (неактивные) товары.</summary>
    public bool IncludeInactive { get; set; }

    /// <summary>Фильтр по единице измерения.</summary>
    public int? UnitId { get; set; }

    /// <summary>Фильтр по наличию внешнего SKU на площадке.</summary>
    public Marketplace? Marketplace { get; set; }

    public ProductSearchSort Sort { get; set; } = ProductSearchSort.Relevance;

    public int Skip { get; set; }

    /// <summary>Размер страницы; по умолчанию 50, максимум 200.</summary>
    public int Take { get; set; } = 50;
}

/// <summary>Строка результата поиска товаров.</summary>
public sealed class ProductSearchItem
{
    public int ProductId { get; set; }
    public string Sku { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int UnitId { get; set; }
    public string UnitShortName { get; set; } = string.Empty;
    public decimal VatRate { get; set; }
    public decimal? StockAtWarehouse { get; set; }
    public decimal? LastPurchasePrice { get; set; }
    public bool IsActive { get; set; }
    public List<string> MarketplaceSkus { get; set; } = new();
    public string? Barcode { get; set; }
}

/// <summary>Результат страницы поиска.</summary>
public sealed class ProductSearchResult
{
    public List<ProductSearchItem> Items { get; set; } = new();
    public int TotalCount { get; set; }
    public bool HasMore { get; set; }
}
