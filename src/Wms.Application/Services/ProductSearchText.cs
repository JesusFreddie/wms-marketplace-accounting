using System.Text;

namespace Wms.Application.Services;

/// <summary>Нормализация поискового текста и построение денормализованного Product.SearchText.</summary>
public static class ProductSearchText
{
    public const int MaxQueryLength = 200;

    /// <summary>Нижний регистр, только буквы и цифры, разделители схлопнуты в один пробел.</summary>
    public static string NormalizeChunk(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var sb = new StringBuilder(value.Length);
        var pendingSpace = false;

        foreach (var raw in value)
        {
            if (char.IsLetterOrDigit(raw))
            {
                if (pendingSpace && sb.Length > 0)
                    sb.Append(' ');
                sb.Append(char.ToLowerInvariant(raw));
                pendingSpace = false;
            }
            else
            {
                pendingSpace = true;
            }
        }

        return sb.ToString();
    }

    public static string NormalizeQuery(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var trimmed = text.Length > MaxQueryLength ? text[..MaxQueryLength] : text;
        return NormalizeChunk(trimmed);
    }

    public static string[] Tokenize(string? text)
    {
        var normalized = NormalizeQuery(text);
        return normalized.Length == 0
            ? Array.Empty<string>()
            : normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    public static bool IsNumericOnly(IReadOnlyList<string> terms)
    {
        if (terms.Count == 0)
            return false;

        foreach (var term in terms)
        {
            foreach (var ch in term)
            {
                if (!char.IsDigit(ch))
                    return false;
            }
        }

        return true;
    }

    /// <summary>Собирает SearchText: SKU, наименование, штрихкод и все внешние SKU площадок.</summary>
    public static string Build(
        string? sku,
        string? name,
        string? barcode,
        IEnumerable<string>? externalSkus = null)
    {
        var parts = new List<string>();
        Add(parts, sku);
        Add(parts, name);
        Add(parts, barcode);

        if (externalSkus is not null)
        {
            foreach (var external in externalSkus)
                Add(parts, external);
        }

        return string.Join(' ', parts);
    }

    private static void Add(List<string> parts, string? value)
    {
        var normalized = NormalizeChunk(value);
        if (normalized.Length > 0)
            parts.Add(normalized);
    }
}
