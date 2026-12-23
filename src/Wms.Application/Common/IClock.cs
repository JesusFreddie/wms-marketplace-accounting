namespace Wms.Application.Common;

/// <summary>Абстракция часов для тестируемости и единого времени создания записей.</summary>
public interface IClock
{
    DateTimeOffset UtcNow { get; }
}
