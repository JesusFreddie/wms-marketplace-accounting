using Wms.Domain.Entities;
using Wms.Domain.Enums;
using Wms.Domain.Rules;

namespace Wms.Domain.Services;

/// <summary>
/// Функциональное ядро проведения: чистая функция, которая по снимку документа, справочникам
/// и остаткам партий строит план проведения (новые партии, движения, обновления строк).
/// Не обращается к хранилищу; время передаётся явным аргументом.
/// </summary>
public static class PostingPlanner
{
    public static PostingPlan Calculate(
        DocumentSnapshot doc,
        IReadOnlyDictionary<int, Product> products,
        IReadOnlyDictionary<int, Unit> units,
        IReadOnlyList<LotStockSnapshot> warehouseLots,
        DateTimeOffset now)
    {
        return doc.Type switch
        {
            DocumentType.Receipt => PlanReceipt(doc, products, units, now),
            DocumentType.Sale => PlanConsumption(doc, products, units, warehouseLots, now, DocumentType.Sale),
            DocumentType.Issue => PlanConsumption(doc, products, units, warehouseLots, now, DocumentType.Issue),
            DocumentType.WriteOff => PlanWriteOff(doc, products, units, warehouseLots, now),
            DocumentType.Capitalization => PlanCapitalization(doc, products, units, warehouseLots, now),
            DocumentType.Transfer => PlanTransfer(doc, products, units, warehouseLots, now),
            _ => throw new DomainException("Неизвестный тип документа.")
        };
    }

    private static PostingPlan PlanReceipt(
        DocumentSnapshot doc,
        IReadOnlyDictionary<int, Product> products,
        IReadOnlyDictionary<int, Unit> units,
        DateTimeOffset now)
    {
        if (doc.Lines.Count == 0)
            throw new DomainException("В документе нет строк для проведения.");

        if (doc.ReceiptKind == ReceiptKind.InTransit)
            return PlanReceiptInTransit(doc, products, units);

        var newLots = new List<NewLotPlan>();
        var movements = new List<MovementPlan>();
        var lines = new List<LinePostPlan>();

        for (var i = 0; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            if (line.Id <= 0)
                throw new DomainException($"Строка {i + 1}: сначала сохраните черновик документа.");

            var (product, unit) = ResolveProductAndUnit(line, i + 1, products, units);
            ValidateLine(line, i + 1, unit, priceAllowed: true);
            var storageQty = DocumentRules.ToStorageQuantity(line.Quantity, line.ConversionFactor);

            var amount = storageQty * line.Price;
            var newLotIndex = newLots.Count;
            newLots.Add(new NewLotPlan(
                line.ProductId, doc.WarehouseId, doc.DocDate, line.Price, storageQty, line.Id, null));

            movements.Add(new MovementPlan(
                DocumentType.Receipt, doc.Id, line.Id, doc.DocDate, doc.WarehouseId, line.ProductId,
                new LotRef.New(newLotIndex), storageQty, amount, now, null,
                Array.Empty<ConsumptionPlan>()));

            lines.Add(new LinePostPlan(i, new LotRef.New(newLotIndex), null, amount));
        }

        return new PostingPlan(newLots, movements, lines);
    }


    private static PostingPlan PlanReceiptInTransit(
        DocumentSnapshot doc,
        IReadOnlyDictionary<int, Product> products,
        IReadOnlyDictionary<int, Unit> units)
    {
        if (doc.ExpectedDeliveryDate is not DateOnly expected)
            throw new DomainException("Укажите дату поставки для прихода в пути.");
        if (expected < doc.DocDate)
            throw new DomainException("Дата поставки не может быть раньше даты документа.");

        var items = new List<NewTransitItemPlan>(doc.Lines.Count);
        for (var i = 0; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            if (line.Id <= 0)
                throw new DomainException($"Строка {i + 1}: сначала сохраните черновик документа.");

            _ = ResolveProductAndUnit(line, i + 1, products, units);
            ValidateLine(line, i + 1, units[products[line.ProductId].UnitId], priceAllowed: true);
            var storageQty = DocumentRules.ToStorageQuantity(line.Quantity, line.ConversionFactor);
            var amount = storageQty * line.Price;

            items.Add(new NewTransitItemPlan(
                line.Id, line.ProductId, doc.WarehouseId, doc.DocDate, expected,
                storageQty, line.UnitId, line.Price, amount));
        }

        return new PostingPlan(
            Array.Empty<NewLotPlan>(),
            Array.Empty<MovementPlan>(),
            Array.Empty<LinePostPlan>(),
            items);
    }

    private static PostingPlan PlanWriteOff(
        DocumentSnapshot doc,
        IReadOnlyDictionary<int, Product> products,
        IReadOnlyDictionary<int, Unit> units,
        IReadOnlyList<LotStockSnapshot> warehouseLots,
        DateTimeOffset now)
    {
        if (!Enum.IsDefined(typeof(WriteOffReason), doc.Reason))
            throw new DomainException("Укажите причину списания.");

        return PlanConsumption(doc, products, units, warehouseLots, now, DocumentType.WriteOff);
    }

    private static PostingPlan PlanConsumption(
        DocumentSnapshot doc,
        IReadOnlyDictionary<int, Product> products,
        IReadOnlyDictionary<int, Unit> units,
        IReadOnlyList<LotStockSnapshot> warehouseLots,
        DateTimeOffset now,
        DocumentType type)
    {
        var validated = ValidateConsumingLines(type, doc.Lines, products, units);
        var candidates = GroupCandidates(warehouseLots);

        var movements = new List<MovementPlan>();
        var lines = new List<LinePostPlan>();

        for (var i = 0; i < validated.Count; i++)
        {
            var v = validated[i];
            var allocations = FifoAllocator.Allocate(
                v.StorageQuantity,
                v.Line.LotId,
                v.Product.Name,
                v.Unit.ShortName,
                i + 1,
                candidates.TryGetValue(v.Product.Id, out var list) ? list : Array.Empty<FifoAllocator.FifoLot>(),
                out var totalCost);

            var consumptions = allocations
                .Select(a => new ConsumptionPlan(a.LotId, a.Quantity, a.UnitCost, a.Amount))
                .ToList();

            movements.Add(new MovementPlan(
                type, doc.Id, v.Line.Id, doc.DocDate, doc.WarehouseId, v.Product.Id,
                null, -v.StorageQuantity, -totalCost, now, null, consumptions));

            if (type == DocumentType.Sale)
            {
                // Сумма строки реализации — выручка; себестоимость хранится в движениях и разбивке.
                lines.Add(new LinePostPlan(i, null, null, v.Line.Quantity * v.Line.Price));
            }
            else
            {
                lines.Add(new LinePostPlan(i, null, 0m, totalCost));
            }
        }

        return new PostingPlan(Array.Empty<NewLotPlan>(), movements, lines);
    }

    private static PostingPlan PlanTransfer(
        DocumentSnapshot doc,
        IReadOnlyDictionary<int, Product> products,
        IReadOnlyDictionary<int, Unit> units,
        IReadOnlyList<LotStockSnapshot> warehouseLots,
        DateTimeOffset now)
    {
        if (doc.WarehouseToId is not int warehouseToId)
            throw new DomainException("Укажите склад-получатель.");
        if (warehouseToId == doc.WarehouseId)
            throw new DomainException("Склад-источник и склад-получатель должны различаться.");

        var validated = ValidateConsumingLines(DocumentType.Transfer, doc.Lines, products, units);
        var candidates = GroupCandidates(warehouseLots);

        var newLots = new List<NewLotPlan>();
        var movements = new List<MovementPlan>();
        var lines = new List<LinePostPlan>();

        for (var i = 0; i < validated.Count; i++)
        {
            var v = validated[i];
            var allocations = FifoAllocator.Allocate(
                v.StorageQuantity,
                null,
                v.Product.Name,
                v.Unit.ShortName,
                i + 1,
                candidates.TryGetValue(v.Product.Id, out var list) ? list : Array.Empty<FifoAllocator.FifoLot>(),
                out var totalCost);

            var consumptions = allocations
                .Select(a => new ConsumptionPlan(a.LotId, a.Quantity, a.UnitCost, a.Amount))
                .ToList();

            // Расход по складу-источнику со списанием по FIFO из его партий.
            movements.Add(new MovementPlan(
                DocumentType.Transfer, doc.Id, v.Line.Id, doc.DocDate, doc.WarehouseId, v.Product.Id,
                null, -v.StorageQuantity, -totalCost, now, null, consumptions));

            // Приход на склад-получатель: на каждую списанную долю партии создаётся партия
            // с тем же количеством и той же себестоимостью, чтобы стоимость не менялась.
            foreach (var allocation in allocations)
            {
                var newLotIndex = newLots.Count;
                newLots.Add(new NewLotPlan(
                    v.Product.Id,
                    warehouseToId,
                    doc.DocDate,
                    allocation.UnitCost,
                    allocation.Quantity,
                    null,
                    null,
                    v.Line.Id));

                movements.Add(new MovementPlan(
                    DocumentType.Transfer, doc.Id, v.Line.Id, doc.DocDate, warehouseToId, v.Product.Id,
                    new LotRef.New(newLotIndex), allocation.Quantity, allocation.Amount, now, null,
                    Array.Empty<ConsumptionPlan>()));
            }

            lines.Add(new LinePostPlan(i, null, 0m, totalCost));
        }

        return new PostingPlan(newLots, movements, lines);
    }

    private static PostingPlan PlanCapitalization(
        DocumentSnapshot doc,
        IReadOnlyDictionary<int, Product> products,
        IReadOnlyDictionary<int, Unit> units,
        IReadOnlyList<LotStockSnapshot> warehouseLots,
        DateTimeOffset now)
    {
        if (doc.Lines.Count == 0)
            throw new DomainException("В документе нет строк для проведения.");

        var balanceByLot = warehouseLots.ToDictionary(b => b.Id);
        var returnStates = new Dictionary<int, ReturnState>();
        var newLots = new List<NewLotPlan>();
        var movements = new List<MovementPlan>();
        var lines = new List<LinePostPlan>();

        for (var i = 0; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            if (line.Id <= 0)
                throw new DomainException($"Строка {i + 1}: сначала сохраните черновик документа.");

            var (product, unit) = ResolveProductAndUnit(line, i + 1, products, units);
            var returnToOriginal = line.ReturnToOriginalLot;
            ValidateLine(line, i + 1, unit, priceAllowed: !returnToOriginal);
            var storageQty = DocumentRules.ToStorageQuantity(line.Quantity, line.ConversionFactor);

            if (returnToOriginal)
            {
                if (line.LotId is not int lotId)
                    throw new DomainException($"Строка {i + 1}: выберите исходную партию для возврата.");
                if (!balanceByLot.TryGetValue(lotId, out var balance))
                    throw new DomainException($"Строка {i + 1}: партия #{lotId} не найдена на складе документа.");
                if (balance.ProductId != product.Id || balance.WarehouseId != doc.WarehouseId)
                    throw new DomainException($"Строка {i + 1}: партия #{lotId} относится к другому товару или складу.");

                if (!returnStates.TryGetValue(lotId, out var state))
                    returnStates[lotId] = state = new ReturnState();

                var capacity = Math.Max(0m, balance.ReturnCapacity - state.Used);
                if (storageQty > capacity)
                {
                    throw new DomainException(
                        $"Строка {i + 1}: в партию #{lotId} можно вернуть не более {FormatQty(capacity)} {unit.ShortName} " +
                        $"(из партии нетто списано {FormatQty(balance.NetConsumedQuantity)}, уже возвращается {FormatQty(state.Used)}).");
                }

                state.Used += storageQty;

                var unitCost = balance.UnitCost;
                var amount = storageQty * unitCost;
                movements.Add(new MovementPlan(
                    DocumentType.Capitalization, doc.Id, line.Id, doc.DocDate, doc.WarehouseId, product.Id,
                    new LotRef.Existing(lotId), storageQty, amount, now, null,
                    Array.Empty<ConsumptionPlan>()));
                lines.Add(new LinePostPlan(i, new LotRef.Existing(lotId), unitCost, amount));
            }
            else
            {
                var newLotIndex = newLots.Count;
                newLots.Add(new NewLotPlan(
                    product.Id, doc.WarehouseId, doc.DocDate, line.Price, storageQty, null, line.Id));

                var amount = storageQty * line.Price;
                movements.Add(new MovementPlan(
                    DocumentType.Capitalization, doc.Id, line.Id, doc.DocDate, doc.WarehouseId, product.Id,
                    new LotRef.New(newLotIndex), storageQty, amount, now, null,
                    Array.Empty<ConsumptionPlan>()));
                lines.Add(new LinePostPlan(i, new LotRef.New(newLotIndex), null, amount));
            }
        }

        return new PostingPlan(newLots, movements, lines);
    }

    private sealed class ReturnState
    {
        public decimal Used { get; set; }
    }

    private static Dictionary<int, List<FifoAllocator.FifoLot>> GroupCandidates(IReadOnlyList<LotStockSnapshot> warehouseLots)
    {
        return warehouseLots
            .GroupBy(l => l.ProductId)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(l => l.DocDate).ThenBy(l => l.Id)
                    .Select(l => new FifoAllocator.FifoLot { Stock = l, Quantity = l.Quantity })
                    .ToList());
    }

    private sealed record ValidatedLine(
        DocumentLineSnapshot Line, Product Product, Unit Unit, decimal StorageQuantity);

    private static List<ValidatedLine> ValidateConsumingLines(
        DocumentType type,
        IReadOnlyList<DocumentLineSnapshot> lines,
        IReadOnlyDictionary<int, Product> products,
        IReadOnlyDictionary<int, Unit> units)
    {
        if (lines.Count == 0)
            throw new DomainException("В документе нет строк для проведения.");

        var result = new List<ValidatedLine>(lines.Count);
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.Id <= 0)
                throw new DomainException($"Строка {i + 1}: сначала сохраните черновик документа.");

            var (product, unit) = ResolveProductAndUnit(line, i + 1, products, units);
            ValidateLine(line, i + 1, unit, priceAllowed: type == DocumentType.Sale);
            var storageQty = DocumentRules.ToStorageQuantity(line.Quantity, line.ConversionFactor);
            result.Add(new ValidatedLine(line, product, unit, storageQty));
        }

        return result;
    }

    private static (Product Product, Unit Unit) ResolveProductAndUnit(
        DocumentLineSnapshot line,
        int lineNumber,
        IReadOnlyDictionary<int, Product> products,
        IReadOnlyDictionary<int, Unit> units)
    {
        if (!products.TryGetValue(line.ProductId, out var product))
            throw new DomainException($"Строка {lineNumber}: товар не найден.");
        if (!units.TryGetValue(product.UnitId, out var unit))
            throw new DomainException($"Строка {lineNumber}: единица измерения товара не найдена.");
        if (line.UnitId != product.UnitId)
            throw new DomainException($"Строка {lineNumber}: единица измерения строки не совпадает с единицей товара.");
        return (product, unit);
    }

    private static void ValidateLine(DocumentLineSnapshot line, int lineNumber, Unit unit, bool priceAllowed)
    {
        try
        {
            DocumentRules.ValidateLineValues(line.Quantity, line.ConversionFactor, line.Price, unit, priceAllowed);
            _ = DocumentRules.ToStorageQuantity(line.Quantity, line.ConversionFactor);
        }
        catch (DomainException ex)
        {
            throw new DomainException($"Строка {lineNumber}: {ex.Message}");
        }
    }

    private static string FormatQty(decimal value) => value.ToString("0.###");
}
