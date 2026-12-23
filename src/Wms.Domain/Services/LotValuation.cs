namespace Wms.Domain.Services;

/// <summary>Расчётные формулы стоимости и остатков партий (чистые функции).</summary>
public static class LotValuation
{
    /// <summary>Сколько ещё можно вернуть в партию: не больше нетто списанного за вычетом уже возвращённого.</summary>
    public static decimal ReturnCapacity(decimal directQuantity, decimal initialQuantity, decimal netConsumedQuantity)
    {
        var alreadyReturned = Math.Max(0m, directQuantity - initialQuantity);
        return Math.Max(0m, netConsumedQuantity - alreadyReturned);
    }
}
