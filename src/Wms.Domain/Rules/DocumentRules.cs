using Wms.Domain.Entities;

namespace Wms.Domain.Rules;

public static class DocumentRules
{
    public const int QuantityScale = 3;
    public const int ConversionFactorScale = 6;

    public static decimal RoundQuantity(decimal value) =>
        decimal.Round(value, QuantityScale, MidpointRounding.AwayFromZero);

    /// <summary>Проверяет количество, коэффициент и цену строки по правилам домена.</summary>
    public static void ValidateLineValues(
        decimal quantity,
        decimal conversionFactor,
        decimal price,
        Unit unit,
        bool priceAllowed)
    {
        if (quantity <= 0)
            throw new DomainException("Количество должно быть больше нуля.");

        if (decimal.Round(quantity, QuantityScale) != quantity)
            throw new DomainException("Количество указывается с точностью не более 3 знаков после запятой.");

        if (!unit.AllowsFractional && quantity != decimal.Truncate(quantity))
            throw new DomainException(
                $"Единица «{unit.ShortName}» не допускает дробное количество. Укажите целое число.");

        if (conversionFactor <= 0)
            throw new DomainException("Коэффициент пересчёта должен быть больше нуля.");

        if (decimal.Round(conversionFactor, ConversionFactorScale) != conversionFactor)
            throw new DomainException("Коэффициент пересчёта указывается с точностью не более 6 знаков после запятой.");

        if (price < 0)
            throw new DomainException("Цена не может быть отрицательной.");

        if (!priceAllowed && price != 0)
            throw new DomainException("В этом документе цена строки не задаётся.");
    }

    /// <summary>Пересчитывает количество строки в единицы хранения (с округлением до 3 знаков).</summary>
    public static decimal ToStorageQuantity(decimal quantity, decimal conversionFactor)
    {
        var result = RoundQuantity(quantity * conversionFactor);
        if (result <= 0)
            throw new DomainException(
                "Количество в единицах хранения после пересчёта должно быть больше нуля (точность — 3 знака).");
        return result;
    }

    /// <summary>Сумма строки черновика. Для расходных документов сумма появится только при проведении (по FIFO).</summary>
    public static decimal CalculateDraftAmount(
        Enums.DocumentType type,
        decimal quantity,
        decimal conversionFactor,
        decimal price,
        bool returnToOriginalLot = false)
    {
        return type switch
        {
            Enums.DocumentType.Receipt => ToStorageQuantity(quantity, conversionFactor) * price,
            Enums.DocumentType.Sale => quantity * price,
            Enums.DocumentType.Issue => 0m,
            Enums.DocumentType.WriteOff => 0m,
            Enums.DocumentType.Transfer => 0m,
            Enums.DocumentType.Capitalization when !returnToOriginalLot =>
                ToStorageQuantity(quantity, conversionFactor) * price,
            Enums.DocumentType.Capitalization => 0m,
            _ => 0m
        };
    }
}
