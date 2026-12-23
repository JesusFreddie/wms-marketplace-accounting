using Wms.Domain.Enums;

namespace Wms.Domain.Services;

/// <summary>Политика нумерации документов: PREFIX-000001 в рамках типа (чистая функция).</summary>
public static class DocumentNumberPolicy
{
    public static string Next(DocumentType type, IEnumerable<string> existingNumbers)
    {
        var prefix = type.Prefix() + "-";
        var max = 0;
        foreach (var number in existingNumbers)
        {
            if (number.Length <= prefix.Length || !number.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                continue;

            if (int.TryParse(number.AsSpan(prefix.Length), out var value) && value > max)
                max = value;
        }

        return $"{prefix}{max + 1:D6}";
    }
}
