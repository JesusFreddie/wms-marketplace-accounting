using Wms.Domain.Rules;

namespace Wms.Domain.Services;

/// <summary>FIFO-аллокация расходного количества по партиям (чистая функция над рабочим множеством).</summary>
public static class FifoAllocator
{
    public sealed record Allocation(int LotId, decimal Quantity, decimal UnitCost, decimal Amount);

    /// <summary>
    /// Рабочая партия в множестве FIFO. Остаток мутируется по мере списания строками
    /// одного документа, поэтому потребление накапливается между строками.
    /// </summary>
    public sealed class FifoLot
    {
        public required LotStockSnapshot Stock { get; init; }
        public decimal Quantity { get; set; }
    }

    /// <summary>
    /// Распределяет <paramref name="storageQuantity"/> по партиям. При указанной партии списывает
    /// только из неё, иначе — по FIFO (порядок задаёт вызывающий через <paramref name="candidates"/>).
    /// </summary>
    public static List<Allocation> Allocate(
        decimal storageQuantity,
        int? specificLotId,
        string productName,
        string unitShortName,
        int lineNumber,
        IReadOnlyList<FifoLot> candidates,
        out decimal totalCost)
    {
        var remaining = storageQuantity;
        var allocations = new List<Allocation>();

        if (specificLotId is int lotId)
        {
            var specific = candidates.FirstOrDefault(c => c.Stock.Id == lotId)
                ?? throw new DomainException(
                    $"Строка {lineNumber}: партия #{lotId} не относится к товару «{productName}» на складе документа.");

            if (specific.Quantity < remaining)
            {
                throw new DomainException(
                    $"Строка {lineNumber}: в партии #{lotId} недостаточно товара «{productName}»: " +
                    $"требуется {FormatQty(storageQuantity)} {unitShortName}, доступно {FormatQty(specific.Quantity)} {unitShortName}.");
            }

            AllocateFrom(specific, remaining, allocations);
            remaining = 0m;
        }
        else
        {
            var available = candidates.Where(c => c.Quantity > 0m).Sum(c => c.Quantity);
            if (available < remaining)
            {
                throw new DomainException(
                    $"Строка {lineNumber}: недостаточно товара «{productName}» на складе: " +
                    $"требуется {FormatQty(storageQuantity)} {unitShortName}, доступно {FormatQty(available)} {unitShortName}.");
            }

            foreach (var lot in candidates)
            {
                if (remaining <= 0m)
                    break;
                if (lot.Quantity <= 0m)
                    continue;

                var take = Math.Min(lot.Quantity, remaining);
                AllocateFrom(lot, take, allocations);
                remaining -= take;
            }

            if (remaining > 0m)
                throw new DomainException($"Строка {lineNumber}: недостаточно товара «{productName}» на складе.");
        }

        totalCost = allocations.Sum(a => a.Amount);
        return allocations;
    }

    private static void AllocateFrom(FifoLot lot, decimal quantity, List<Allocation> allocations)
    {
        var amount = quantity * lot.Stock.UnitCost;
        lot.Quantity -= quantity;
        allocations.Add(new Allocation(lot.Stock.Id, quantity, lot.Stock.UnitCost, amount));
    }

    private static string FormatQty(decimal value) => value.ToString("0.###");
}
