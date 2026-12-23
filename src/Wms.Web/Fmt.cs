using System.Globalization;

namespace Wms.Web;

/// <summary>Форматирование чисел и дат для русского интерфейса.</summary>
public static class Fmt
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string Money(decimal value) => value.ToString("N2", Ru).Replace('-', '−') + " ₽";

    public static string MoneyShort(decimal value) => Compact(value) + " ₽";

    public static string MoneySigned(decimal value) => (value > 0 ? "+" : string.Empty) + Money(value);

    public static string Qty(decimal value) => value.ToString("0.###", Ru).Replace('-', '−');

    public static string QtySigned(decimal value) => (value > 0 ? "+" : string.Empty) + Qty(value);

    public static string Num(decimal value, string format = "0.##") => value.ToString(format, Ru);

    public static string Percent(decimal value) => value.ToString("0.#", Ru) + " %";

    public static string PercentOrDash(decimal? value) => value is decimal v ? Percent(v) : "—";

    public static string Date(DateOnly value) => value.ToString("dd.MM.yyyy", Ru);

    public static string DateShort(DateOnly value) => value.ToString("dd.MM", Ru);

    public static string When(DateTimeOffset value) => value.ToLocalTime().ToString("dd.MM.yyyy HH:mm", Ru);

    public static string Iso(DateOnly value) => value.ToString("yyyy-MM-dd", Inv);

    public static string Svg(decimal value) => value.ToString("0.##", Inv);

    public static string StylePercent(decimal value) =>
        value.ToString("0.##", Inv) + "%";

    public static string Compact(decimal value)
    {
        var abs = Math.Abs(value);
        if (abs >= 1_000_000m)
            return (value / 1_000_000m).ToString("0.#", Ru) + " млн";
        if (abs >= 1_000m)
            return (value / 1_000m).ToString("0.#", Ru) + " тыс.";
        return value.ToString("0", Ru);
    }

    public static string AxisTick(decimal value)
    {
        if (Math.Abs(value) >= 1_000_000m)
            return Compact(value);
        return value.ToString("N0", Ru);
    }
}
