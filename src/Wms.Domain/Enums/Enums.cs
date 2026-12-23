namespace Wms.Domain.Enums;

/// <summary>Тип склада.</summary>
public enum WarehouseKind
{
    Own = 1,
    Fbo = 2,
    Transit = 3
}

/// <summary>Тип прихода товара: обычный увеличивает остаток, «в пути» — отдельный регистр.</summary>
public enum ReceiptKind
{
    Regular = 0,
    InTransit = 1
}

/// <summary>Статус строки регистра товаров в пути.</summary>
public enum TransitStatus
{
    InTransit = 0,
    Arrived = 1,
    Cancelled = 2
}

/// <summary>Статус документа. Сторнирование не меняет статус, а фиксируется в ReversedAt.</summary>
public enum DocumentStatus
{
    Draft = 0,
    Posted = 1
}

/// <summary>Тип документа движения товара.</summary>
public enum DocumentType
{
    Receipt = 1,
    Sale = 2,
    Issue = 3,
    Capitalization = 4,
    WriteOff = 5,
    Transfer = 6
}

/// <summary>Маркетплейс.</summary>
public enum Marketplace
{
    Ozon = 1,
    Wildberries = 2,
    Other = 3
}

/// <summary>Источник записи затраты.</summary>
public enum ExpenseSource
{
    Manual = 1,
    SaleForm = 2,
    Import = 3
}

/// <summary>Статус записи затраты. Черновик не влияет на отчёты.</summary>
public enum ExpenseStatus
{
    Draft = 0,
    Posted = 1
}

/// <summary>Причина списания.</summary>
public enum WriteOffReason
{
    Shortage = 1,
    Damage = 2,
    Defect = 3,
    Spoilage = 4,
    HouseholdNeeds = 5
}

public static class EnumLabels
{
    public static string ToTitle(this WarehouseKind value) => value switch
    {
        WarehouseKind.Own => "Собственный",
        WarehouseKind.Fbo => "ФБО-площадка",
        WarehouseKind.Transit => "Транзит",
        _ => value.ToString()
    };

    public static string ToTitle(this ReceiptKind value) => value switch
    {
        ReceiptKind.Regular => "Обычный",
        ReceiptKind.InTransit => "В пути",
        _ => value.ToString()
    };

    public static string ToTitle(this TransitStatus value) => value switch
    {
        TransitStatus.InTransit => "В пути",
        TransitStatus.Arrived => "Прибыл",
        TransitStatus.Cancelled => "Отменён",
        _ => value.ToString()
    };

    public static string ToTitle(this DocumentStatus value) => value switch
    {
        DocumentStatus.Draft => "Черновик",
        DocumentStatus.Posted => "Проведён",
        _ => value.ToString()
    };

    public static string ToTitle(this DocumentType value) => value switch
    {
        DocumentType.Receipt => "Приход",
        DocumentType.Sale => "Реализация",
        DocumentType.Issue => "Расход",
        DocumentType.Capitalization => "Оприходывание",
        DocumentType.WriteOff => "Списание",
        DocumentType.Transfer => "Перемещение",
        _ => value.ToString()
    };

    public static string PluralTitle(this DocumentType value) => value switch
    {
        DocumentType.Receipt => "Приходы",
        DocumentType.Sale => "Реализации",
        DocumentType.Issue => "Расходы",
        DocumentType.Capitalization => "Оприходования",
        DocumentType.WriteOff => "Списания",
        DocumentType.Transfer => "Перемещения",
        _ => value.ToString()
    };

    public static string ToTitle(this Marketplace value) => value switch
    {
        Marketplace.Ozon => "Ozon",
        Marketplace.Wildberries => "Wildberries",
        Marketplace.Other => "Другая площадка",
        _ => value.ToString()
    };

    public static string ToTitle(this WriteOffReason value) => value switch
    {
        WriteOffReason.Shortage => "Недостача",
        WriteOffReason.Damage => "Бой / повреждение",
        WriteOffReason.Defect => "Брак",
        WriteOffReason.Spoilage => "Порча",
        WriteOffReason.HouseholdNeeds => "Хознужды",
        _ => value.ToString()
    };

    public static string ToTitle(this ExpenseSource value) => value switch
    {
        ExpenseSource.Manual => "Вручную",
        ExpenseSource.SaleForm => "Форма реализации",
        ExpenseSource.Import => "Импорт",
        _ => value.ToString()
    };

    public static string ToTitle(this ExpenseStatus value) => value switch
    {
        ExpenseStatus.Draft => "Черновик",
        ExpenseStatus.Posted => "Проведена",
        _ => value.ToString()
    };

    public static string Prefix(this DocumentType value) => value switch
    {
        DocumentType.Receipt => "REC",
        DocumentType.Sale => "SALE",
        DocumentType.Issue => "ISS",
        DocumentType.Capitalization => "CAP",
        DocumentType.WriteOff => "WO",
        DocumentType.Transfer => "TRF",
        _ => "DOC"
    };

    public static string Description(this DocumentType value) => value switch
    {
        DocumentType.Receipt => "Поступление товара от поставщика. Каждая строка создаёт новую партию по цене строки.",
        DocumentType.Sale => "Продажа с выручкой. Себестоимость списывается по FIFO из партий склада.",
        DocumentType.Issue => "Выбытие без выручки: выдача, отгрузка без факта продажи.",
        DocumentType.Capitalization => "Прочее поступление: излишки, возвраты. Создаёт партию или возвращает количество в исходную партию.",
        DocumentType.WriteOff => "Недостача, бой, брак, порча, хознужды. Стоимость определяется по FIFO.",
        DocumentType.Transfer => "Перемещение между складами: списание с источника по FIFO и создание партии на получателе по той же себестоимости.",
        _ => string.Empty
    };
}
