using Wms.Domain.Entities;
using Wms.Domain.Rules;

namespace Wms.Domain.Services;

/// <summary>
/// Функциональное ядро сторнирования: по исходным движениям документа и доступным остаткам партий
/// строит план обратных движений. Чистая функция — не обращается к хранилищу.
/// </summary>
public static class ReversalPlanner
{
    public static IReadOnlyList<MovementPlan> Calculate(
        IReadOnlyList<StockMovement> movements,
        IReadOnlyDictionary<int, decimal> availableQuantityByLot,
        DateTimeOffset now)
    {
        var lotRemovals = movements
            .Where(m => m.LotId.HasValue && m.Quantity > 0)
            .GroupBy(m => m.LotId!.Value)
            .ToDictionary(g => g.Key, g => g.Sum(m => m.Quantity));

        foreach (var (lotId, quantity) in lotRemovals)
        {
            if (!availableQuantityByLot.TryGetValue(lotId, out var available))
                throw new DomainException($"Партия #{lotId} не найдена.");

            if (available < quantity)
            {
                throw new DomainException(
                    $"Невозможно сторнировать документ: из партии #{lotId} уже выбыл товар " +
                    $"(остаток {FormatQty(available)}, нужно снять {FormatQty(quantity)}). " +
                    "Сначала сторнируйте более поздние расходные операции.");
            }
        }

        var result = new List<MovementPlan>(movements.Count);
        foreach (var original in movements)
        {
            var consumptions = original.Consumptions
                .Select(c => new ConsumptionPlan(c.LotId, c.Quantity, c.UnitCost, c.Amount))
                .ToList();

            result.Add(new MovementPlan(
                original.DocType,
                original.DocumentId,
                original.DocLineId,
                original.DocDate,
                original.WarehouseId,
                original.ProductId,
                original.LotId is int lotId ? new LotRef.Existing(lotId) : null,
                -original.Quantity,
                -original.Amount,
                now,
                original.Id,
                consumptions));
        }

        return result;
    }

    private static string FormatQty(decimal value) => value.ToString("0.###");
}
