using Wms.Domain.Enums;

namespace Wms.Domain.Entities;

/// <summary>Вид затраты (справочник). IsVariable = true — переменные затраты, false — косвенные.</summary>
public class ExpenseKind
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool IsVariable { get; set; }
    public int SortOrder { get; set; }
}

/// <summary>
/// Запись регистра затрат. После проведения не изменяется: исправление — сторно
/// новой записью с отрицательной суммой и ссылкой ReversalOfEntryId.
/// </summary>
public class ExpenseEntry
{
    public int Id { get; set; }
    public int ExpenseKindId { get; set; }
    public DateOnly ExpenseDate { get; set; }
    public decimal Amount { get; set; }
    public decimal? VatAmount { get; set; }
    public string Currency { get; set; } = "RUB";

    /// <summary>Площадка; null — без привязки к площадке.</summary>
    public Marketplace? Marketplace { get; set; }

    /// <summary>Прямая привязка к документу реализации.</summary>
    public int? SaleId { get; set; }

    /// <summary>Прямая привязка к строке реализации.</summary>
    public int? SaleLineId { get; set; }

    /// <summary>Прямая привязка к товару.</summary>
    public int? ProductId { get; set; }

    /// <summary>Склад (хранение, логистика), если применимо.</summary>
    public int? WarehouseId { get; set; }

    /// <summary>Денормализованный месяц "YYYY-MM" для быстрых разрезов.</summary>
    public string Period { get; set; } = string.Empty;

    public ExpenseSource Source { get; set; } = ExpenseSource.Manual;

    /// <summary>Ключ идемпотентности; уникален в паре с площадкой.</summary>
    public string? ExternalKey { get; set; }

    public string? Comment { get; set; }
    public string? DocumentNumber { get; set; }
    public ExpenseStatus Status { get; set; } = ExpenseStatus.Draft;
    public DateTimeOffset? PostedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Ссылка на исходную запись, если это сторно.</summary>
    public int? ReversalOfEntryId { get; set; }

    public bool IsReversal => ReversalOfEntryId.HasValue;

    public ExpenseKind? Kind { get; set; }
}

/// <summary>Предустановленные виды затрат: коды и реквизиты справочника.</summary>
public static class ExpenseKindCatalog
{
    public const string Commission = "Commission";
    public const string Logistics = "Logistics";
    public const string LastMile = "LastMile";
    public const string Acquiring = "Acquiring";
    public const string Storage = "Storage";
    public const string Advertising = "Advertising";
    public const string Penalty = "Penalty";
    public const string Other = "Other";

    public sealed record Definition(int Id, string Code, string Name, bool IsVariable, int SortOrder);

    public static IReadOnlyList<Definition> All { get; } = new[]
    {
        new Definition(1, Commission, "Комиссия площадки", true, 10),
        new Definition(2, Logistics, "Логистика и доставка", true, 20),
        new Definition(3, LastMile, "Последняя миля", true, 30),
        new Definition(4, Acquiring, "Эквайринг", true, 40),
        new Definition(5, Storage, "Хранение", false, 50),
        new Definition(6, Advertising, "Реклама и продвижение", false, 60),
        new Definition(7, Penalty, "Штрафы и удержания", false, 70),
        new Definition(8, Other, "Прочие", false, 80)
    };

    public static Definition Get(string code) =>
        All.First(d => string.Equals(d.Code, code, StringComparison.OrdinalIgnoreCase));
}
