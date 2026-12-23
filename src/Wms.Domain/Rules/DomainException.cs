namespace Wms.Domain.Rules;

/// <summary>Исключение нарушения бизнес-правила. Сообщение предназначено для пользователя.</summary>
public class DomainException : Exception
{
    public DomainException(string message) : base(message)
    {
    }
}
