using Wms.Application.Abstractions;
using Wms.Application.Common;
using Wms.Domain.Entities;
using Wms.Domain.Enums;
using Wms.Domain.Rules;
using Wms.Domain.Services;

namespace Wms.Application.Services;

/// <summary>
/// Imperative shell вокруг функционального ядра проведения/сторнирования:
/// загружает состояние через репозитории, вызывает чистые планировщики
/// (<see cref="PostingPlanner"/>, <see cref="ReversalPlanner"/>) и применяет
/// полученный план к сущностям EF.
/// </summary>
public sealed class DocumentPostingService
{
    private readonly IWmsUnitOfWorkFactory _uowFactory;
    private readonly IClock _clock;

    public DocumentPostingService(IWmsUnitOfWorkFactory uowFactory, IClock clock)
    {
        _uowFactory = uowFactory;
        _clock = clock;
    }

    private sealed record CatalogContext(
        Dictionary<int, Product> Products, Dictionary<int, Unit> Units);

    // ---------------------------------------------------------------- Проведение

    public async Task<Result> PostAsync(DocumentType type, int documentId, CancellationToken ct = default)
    {
        try
        {
            if (!Enum.IsDefined(typeof(DocumentType), type))
                throw new DomainException("Неизвестный тип документа.");

            await using var uow = _uowFactory.Create();
            await using var tx = await uow.BeginTransactionAsync(ct);

            switch (type)
            {
                case DocumentType.Receipt:
                    await PostReceiptAsync(uow, documentId, ct);
                    break;
                case DocumentType.Sale:
                    await PostSaleAsync(uow, documentId, ct);
                    break;
                case DocumentType.Issue:
                    await PostIssueAsync(uow, documentId, ct);
                    break;
                case DocumentType.Capitalization:
                    await PostCapitalizationAsync(uow, documentId, ct);
                    break;
                case DocumentType.WriteOff:
                    await PostWriteOffAsync(uow, documentId, ct);
                    break;
                case DocumentType.Transfer:
                    await PostTransferAsync(uow, documentId, ct);
                    break;
                default:
                    throw new DomainException("Неизвестный тип документа.");
            }

            await uow.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Result.Ok();
        }
        catch (DomainException ex)
        {
            return Result.Fail(ex.Message);
        }
    }

    private async Task PostReceiptAsync(IWmsUnitOfWork uow, int id, CancellationToken ct)
    {
        var doc = await uow.Receipts.GetByIdAsync(id, ct)
                  ?? throw new DomainException("Приход не найден.");
        EnsureDraft(doc);
        var catalog = await LoadCatalogAsync(uow, doc.WarehouseId, ct);
        var lots = await LoadWarehouseLotsAsync(uow, doc.WarehouseId, ct);
        var now = _clock.UtcNow;

        var plan = PostingPlanner.Calculate(ToSnapshot(doc), catalog.Products, catalog.Units, lots, now);
        await ApplyPlanAsync(uow, doc, doc.Lines, plan, now, ct);
    }

    private async Task PostSaleAsync(IWmsUnitOfWork uow, int id, CancellationToken ct)
    {
        var doc = await uow.Sales.GetByIdAsync(id, ct)
                  ?? throw new DomainException("Реализация не найдена.");
        EnsureDraft(doc);
        var catalog = await LoadCatalogAsync(uow, doc.WarehouseId, ct);

        // Идемпотентность импорта продаж: пара (площадка, внешний заказ) уникальна.
        // Повторная проверка на случай, если черновик был сохранён до появления дубля.
        if (!string.IsNullOrWhiteSpace(doc.ExternalOrderId) && doc.Marketplace is Marketplace headerMp)
        {
            var headerOrder = doc.ExternalOrderId.Trim();
            var others = await uow.Sales.GetAllAsync(ct);
            if (others.Any(x =>
                    x.Id != doc.Id &&
                    x.Marketplace == headerMp &&
                    string.Equals(x.ExternalOrderId, headerOrder, StringComparison.OrdinalIgnoreCase)))
            {
                throw new DomainException(
                    $"Заказ {headerMp.ToTitle()} №{headerOrder} уже зарегистрирован в системе.");
            }
        }

        var keys = new HashSet<(Marketplace, string)>();
        foreach (var saleLine in doc.Lines)
        {
            if (saleLine.Marketplace is null || saleLine.ExternalOrderId is null)
                continue;

            var key = (saleLine.Marketplace.Value, saleLine.ExternalOrderId);
            if (!keys.Add(key))
            {
                throw new DomainException(
                    $"Заказ {key.Item1.ToTitle()} №{key.Item2} указан в документе более одного раза.");
            }

            if (await uow.Sales.IsExternalOrderTakenAsync(key.Item1, key.Item2, doc.Id, ct))
            {
                throw new DomainException(
                    $"Заказ {key.Item1.ToTitle()} №{key.Item2} уже зарегистрирован в системе.");
            }
        }

        var lots = await LoadWarehouseLotsAsync(uow, doc.WarehouseId, ct);
        var now = _clock.UtcNow;

        var plan = PostingPlanner.Calculate(ToSnapshot(doc), catalog.Products, catalog.Units, lots, now);
        await ApplyPlanAsync(uow, doc, doc.Lines, plan, now, ct);

        // Удержания площадки (комиссия, логистика) попадают в отдельный регистр затрат.
        await ExpenseService.SyncSaleExpensesAsync(uow, doc, now, ct);
    }

    private async Task PostIssueAsync(IWmsUnitOfWork uow, int id, CancellationToken ct)
    {
        var doc = await uow.Issues.GetByIdAsync(id, ct)
                  ?? throw new DomainException("Расход не найден.");
        EnsureDraft(doc);
        var catalog = await LoadCatalogAsync(uow, doc.WarehouseId, ct);
        var lots = await LoadWarehouseLotsAsync(uow, doc.WarehouseId, ct);
        var now = _clock.UtcNow;

        var plan = PostingPlanner.Calculate(ToSnapshot(doc), catalog.Products, catalog.Units, lots, now);
        await ApplyPlanAsync(uow, doc, doc.Lines, plan, now, ct);
    }

    private async Task PostWriteOffAsync(IWmsUnitOfWork uow, int id, CancellationToken ct)
    {
        var doc = await uow.WriteOffs.GetByIdAsync(id, ct)
                  ?? throw new DomainException("Списание не найдено.");
        EnsureDraft(doc);
        var catalog = await LoadCatalogAsync(uow, doc.WarehouseId, ct);
        var lots = await LoadWarehouseLotsAsync(uow, doc.WarehouseId, ct);
        var now = _clock.UtcNow;

        var plan = PostingPlanner.Calculate(ToSnapshot(doc), catalog.Products, catalog.Units, lots, now);
        await ApplyPlanAsync(uow, doc, doc.Lines, plan, now, ct);
    }

    private async Task PostCapitalizationAsync(IWmsUnitOfWork uow, int id, CancellationToken ct)
    {
        var doc = await uow.Capitalizations.GetByIdAsync(id, ct)
                  ?? throw new DomainException("Оприходывание не найдено.");
        EnsureDraft(doc);
        var catalog = await LoadCatalogAsync(uow, doc.WarehouseId, ct);
        var lots = await LoadWarehouseLotsAsync(uow, doc.WarehouseId, ct);
        var now = _clock.UtcNow;

        var plan = PostingPlanner.Calculate(ToSnapshot(doc), catalog.Products, catalog.Units, lots, now);
        await ApplyPlanAsync(uow, doc, doc.Lines, plan, now, ct);
    }

    private async Task PostTransferAsync(IWmsUnitOfWork uow, int id, CancellationToken ct)
    {
        var doc = await uow.Transfers.GetByIdAsync(id, ct)
                  ?? throw new DomainException("Перемещение не найдено.");
        EnsureDraft(doc);
        if (doc.WarehouseFromId == doc.WarehouseToId)
            throw new DomainException("Склад-источник и склад-получатель должны различаться.");
        _ = await uow.Warehouses.GetByIdAsync(doc.WarehouseToId, ct)
            ?? throw new DomainException("Склад-получатель не найден.");
        var catalog = await LoadCatalogAsync(uow, doc.WarehouseFromId, ct);
        var lots = await LoadWarehouseLotsAsync(uow, doc.WarehouseFromId, ct);
        var now = _clock.UtcNow;

        var plan = PostingPlanner.Calculate(ToSnapshot(doc), catalog.Products, catalog.Units, lots, now);
        await ApplyPlanAsync(uow, doc, doc.Lines, plan, now, ct);
    }

    // ---------------------------------------------------------------- Сторнирование

    public async Task<Result> ReverseAsync(DocumentType type, int documentId, CancellationToken ct = default)
    {
        try
        {
            if (!Enum.IsDefined(typeof(DocumentType), type))
                throw new DomainException("Неизвестный тип документа.");

            await using var uow = _uowFactory.Create();
            await using var tx = await uow.BeginTransactionAsync(ct);

            IDocument doc = type switch
            {
                DocumentType.Receipt => await uow.Receipts.GetByIdAsync(documentId, ct) ?? throw new DomainException("Приход не найден."),
                DocumentType.Sale => await uow.Sales.GetByIdAsync(documentId, ct) ?? throw new DomainException("Реализация не найдена."),
                DocumentType.Issue => await uow.Issues.GetByIdAsync(documentId, ct) ?? throw new DomainException("Расход не найден."),
                DocumentType.Capitalization => await uow.Capitalizations.GetByIdAsync(documentId, ct) ?? throw new DomainException("Оприходывание не найдено."),
                DocumentType.WriteOff => await uow.WriteOffs.GetByIdAsync(documentId, ct) ?? throw new DomainException("Списание не найдено."),
                DocumentType.Transfer => await uow.Transfers.GetByIdAsync(documentId, ct) ?? throw new DomainException("Перемещение не найдено."),
                _ => throw new DomainException("Неизвестный тип документа.")
            };

            if (doc.Status != DocumentStatus.Posted)
                throw new DomainException("Сторнировать можно только проведённый документ.");
            if (doc.ReversedAt is not null)
                throw new DomainException("Документ уже сторнирован.");

            var movements = await uow.Movements.ListByDocumentAsync(type, documentId, ct);
            var now = _clock.UtcNow;

            // Приход «в пути» отменяется переводом строк регистра в Cancelled;
            // если часть строк уже оприходована — сначала сторнируем их движения.
            if (doc is Receipt inTransitReceipt && inTransitReceipt.Kind == ReceiptKind.InTransit)
            {
                var transitItems = await uow.TransitItems.ListByReceiptAsync(documentId, ct);
                if (transitItems.Count == 0)
                    throw new DomainException("У прихода в пути нет строк для отмены.");

                if (movements.Count > 0)
                    await AddReversalMovementsAsync(uow, movements, now);

                foreach (var item in transitItems.Where(i => i.Status != TransitStatus.Cancelled))
                    item.Status = TransitStatus.Cancelled;

                doc.ReversedAt = now;
                await uow.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return Result.Ok();
            }

            if (movements.Count == 0)
                throw new DomainException("У документа нет движений для сторнирования.");

            await AddReversalMovementsAsync(uow, movements, now);
            doc.ReversedAt = now;

            if (doc is Sale sale)
                await ExpenseService.ReverseSaleExpensesAsync(uow, sale, now, ct);

            await uow.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Result.Ok();
        }
        catch (DomainException ex)
        {
            return Result.Fail(ex.Message);
        }
    }

    // ---------------------------------------------------------------- Оприходование товаров в пути

    /// <summary>Оприходовать все оставшиеся строки в пути по документу прихода.</summary>
    public async Task<Result> ArriveReceiptAsync(
        int receiptId, DateOnly? actualDate = null, CancellationToken ct = default)
    {
        try
        {
            await using var uow = _uowFactory.Create();
            await using var tx = await uow.BeginTransactionAsync(ct);

            var receipt = await uow.Receipts.GetByIdAsync(receiptId, ct)
                          ?? throw new DomainException("Приход не найден.");
            EnsureArrivable(receipt);
            var arrivalDate = ResolveArrivalDate(receipt, actualDate);

            var items = await uow.TransitItems.ListByReceiptAsync(receiptId, ct);
            var active = items.Where(i => i.Status == TransitStatus.InTransit).ToList();
            if (active.Count == 0)
            {
                throw new DomainException(items.Any(i => i.Status == TransitStatus.Arrived)
                    ? "Документ уже оприходован."
                    : "В документе нет строк в пути для оприходования.");
            }

            await ArriveItemsAsync(uow, receipt, active, arrivalDate, _clock.UtcNow, ct);
            receipt.ArrivedAt = arrivalDate;

            await uow.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Result.Ok();
        }
        catch (DomainException ex)
        {
            return Result.Fail(ex.Message);
        }
    }

    /// <summary>Оприходовать одну строку регистра товаров в пути.</summary>
    public async Task<Result> ArriveTransitItemAsync(
        int transitItemId, DateOnly? actualDate = null, CancellationToken ct = default)
    {
        try
        {
            await using var uow = _uowFactory.Create();
            await using var tx = await uow.BeginTransactionAsync(ct);

            var item = await uow.TransitItems.GetByIdAsync(transitItemId, ct)
                       ?? throw new DomainException("Строка товара в пути не найдена.");
            if (item.Status == TransitStatus.Arrived)
                throw new DomainException("Строка уже оприходована.");
            if (item.Status == TransitStatus.Cancelled)
                throw new DomainException("Строка отменена и не может быть оприходована.");

            var receipt = await uow.Receipts.GetByIdAsync(item.ReceiptId, ct)
                          ?? throw new DomainException("Приход не найден.");
            EnsureArrivable(receipt);
            var arrivalDate = ResolveArrivalDate(receipt, actualDate);

            await ArriveItemsAsync(uow, receipt, new[] { item }, arrivalDate, _clock.UtcNow, ct);
            receipt.ArrivedAt = arrivalDate;

            await uow.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Result.Ok();
        }
        catch (DomainException ex)
        {
            return Result.Fail(ex.Message);
        }
    }

    private static void EnsureArrivable(Receipt receipt)
    {
        if (receipt.Kind != ReceiptKind.InTransit)
            throw new DomainException("Оприходовать можно только приход товара в пути.");
        if (receipt.Status != DocumentStatus.Posted)
            throw new DomainException("Оприходовать можно только проведённый приход в пути.");
        if (receipt.ReversedAt is not null)
            throw new DomainException("Приход сторнирован и не может быть оприходован.");
    }

    private DateOnly ResolveArrivalDate(Receipt receipt, DateOnly? actualDate)
    {
        var date = actualDate ?? DateOnly.FromDateTime(_clock.UtcNow.UtcDateTime);
        if (date < receipt.DocDate)
            throw new DomainException("Фактическая дата поступления не может быть раньше даты документа.");
        return date;
    }

    private static async Task ArriveItemsAsync(
        IWmsUnitOfWork uow,
        Receipt receipt,
        IReadOnlyList<TransitItem> items,
        DateOnly arrivalDate,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var linesById = receipt.Lines.ToDictionary(l => l.Id);

        // Защита от дублей: сумма количеств приходных движений по документу
        // не может превышать сумму строк документа.
        var existingMovements = await uow.Movements.ListByDocumentAsync(DocumentType.Receipt, receipt.Id, ct);
        var existingPositive = existingMovements.Where(m => !m.IsReversal && m.Quantity > 0).ToList();
        var arrivedLineIds = existingPositive.Select(m => m.DocLineId).ToHashSet();
        foreach (var item in items)
        {
            if (arrivedLineIds.Contains(item.ReceiptLineId))
                throw new DomainException("По строке документа уже создано движение прихода.");
        }

        var totalLineQuantity = receipt.Lines
            .Sum(l => DocumentRules.ToStorageQuantity(l.Quantity, l.ConversionFactor));
        var existingQuantity = existingPositive.Sum(m => m.Quantity);
        var newQuantity = items.Sum(i => i.Quantity);
        if (existingQuantity + newQuantity > totalLineQuantity)
        {
            throw new DomainException(
                "Сумма количеств движений прихода превысила бы сумму строк документа.");
        }

        var created = new List<(TransitItem Item, ReceiptLine Line, Lot Lot)>(items.Count);
        foreach (var item in items)
        {
            if (!linesById.TryGetValue(item.ReceiptLineId, out var line))
                throw new DomainException($"Строка документа #{item.ReceiptLineId} не найдена.");

            var lot = new Lot
            {
                ProductId = item.ProductId,
                WarehouseId = item.WarehouseId,
                ReceiptLineId = item.ReceiptLineId,
                UnitCost = item.Price,
                InitialQuantity = item.Quantity,
                DocDate = arrivalDate
            };
            uow.Lots.Add(lot);
            created.Add((item, line, lot));
        }

        // Id партий нужны движениям и строкам документа.
        await uow.SaveChangesAsync(ct);

        foreach (var (item, line, lot) in created)
        {
            uow.Movements.Add(new StockMovement
            {
                DocType = DocumentType.Receipt,
                DocumentId = receipt.Id,
                DocLineId = item.ReceiptLineId,
                DocDate = arrivalDate,
                WarehouseId = item.WarehouseId,
                ProductId = item.ProductId,
                LotId = lot.Id,
                Quantity = item.Quantity,
                Amount = item.Amount,
                CreatedAt = now
            });

            line.LotId = lot.Id;
            item.Status = TransitStatus.Arrived;
            item.ArrivedAt = now;
        }
    }

    private async Task AddReversalMovementsAsync(
        IWmsUnitOfWork uow,
        IReadOnlyList<StockMovement> movements,
        DateTimeOffset now)
    {
        // Для приходных движений с прямым LotId собираем текущие остатки партий:
        // нельзя забрать из партии то, что уже выбыло в более поздних операциях.
        var lotIds = movements
            .Where(m => m.LotId.HasValue && m.Quantity > 0)
            .Select(m => m.LotId!.Value)
            .Distinct()
            .ToList();

        var availableByLot = new Dictionary<int, decimal>();
        foreach (var lotId in lotIds)
        {
            var balance = (await uow.Lots.GetBalancesAsync(lotId: lotId))
                .FirstOrDefault(b => b.Lot.Id == lotId);
            if (balance is not null)
                availableByLot[lotId] = balance.Quantity;
        }

        var plan = ReversalPlanner.Calculate(movements, availableByLot, now);
        foreach (var movementPlan in plan)
        {
            var reversal = new StockMovement
            {
                DocType = movementPlan.DocType,
                DocumentId = movementPlan.DocumentId,
                DocLineId = movementPlan.DocLineId,
                DocDate = movementPlan.DocDate,
                WarehouseId = movementPlan.WarehouseId,
                ProductId = movementPlan.ProductId,
                LotId = movementPlan.Lot is LotRef.Existing existing ? existing.Id : null,
                Quantity = movementPlan.Quantity,
                Amount = movementPlan.Amount,
                CreatedAt = movementPlan.CreatedAt,
                ReversalOfMovementId = movementPlan.ReversalOfMovementId
            };

            // Восстановление ранее списанных партий: положительные величины в разбивке,
            // знак восстанавливается по признаку ReversalOfMovementId у движения.
            foreach (var c in movementPlan.Consumptions)
            {
                reversal.Consumptions.Add(new LotConsumption
                {
                    LotId = c.LotId,
                    Quantity = c.Quantity,
                    UnitCost = c.UnitCost,
                    Amount = c.Amount
                });
            }

            uow.Movements.Add(reversal);
        }
    }

    // ---------------------------------------------------------------- Применение плана

    private static async Task ApplyPlanAsync(
        IWmsUnitOfWork uow,
        IDocument doc,
        IReadOnlyList<IDocumentLine> lines,
        PostingPlan plan,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var createdLots = new List<Lot>(plan.NewLots.Count);
        foreach (var newLot in plan.NewLots)
        {
            var lot = new Lot
            {
                ProductId = newLot.ProductId,
                WarehouseId = newLot.WarehouseId,
                ReceiptLineId = newLot.ReceiptLineId,
                CapitalizationLineId = newLot.CapitalizationLineId,
                TransferLineId = newLot.TransferLineId,
                UnitCost = newLot.UnitCost,
                InitialQuantity = newLot.InitialQuantity,
                DocDate = newLot.DocDate
            };
            uow.Lots.Add(lot);
            createdLots.Add(lot);
        }

        // Новым партиям нужен Id до создания ссылающихся на них движений.
        if (createdLots.Count > 0)
            await uow.SaveChangesAsync(ct);

        foreach (var linePlan in plan.Lines)
        {
            var line = lines[linePlan.LineIndex];
            if (linePlan.Lot is not null)
                line.LotId = ResolveLotId(linePlan.Lot, createdLots);
            if (linePlan.Price is decimal price)
                line.Price = price;
            line.Amount = linePlan.Amount;
        }

        foreach (var movementPlan in plan.Movements)
        {
            var movement = new StockMovement
            {
                DocType = movementPlan.DocType,
                DocumentId = movementPlan.DocumentId,
                DocLineId = movementPlan.DocLineId,
                DocDate = movementPlan.DocDate,
                WarehouseId = movementPlan.WarehouseId,
                ProductId = movementPlan.ProductId,
                LotId = movementPlan.Lot is null ? null : ResolveLotId(movementPlan.Lot, createdLots),
                Quantity = movementPlan.Quantity,
                Amount = movementPlan.Amount,
                CreatedAt = movementPlan.CreatedAt,
                ReversalOfMovementId = movementPlan.ReversalOfMovementId
            };

            foreach (var c in movementPlan.Consumptions)
            {
                movement.Consumptions.Add(new LotConsumption
                {
                    LotId = c.LotId,
                    Quantity = c.Quantity,
                    UnitCost = c.UnitCost,
                    Amount = c.Amount
                });
            }

            uow.Movements.Add(movement);
        }

        if (plan.NewTransitItems is { Count: > 0 } newTransitItems)
        {
            if (doc is not Receipt)
                throw new DomainException("Строки товаров в пути допустимы только для прихода.");

            foreach (var item in newTransitItems)
            {
                uow.TransitItems.Add(new TransitItem
                {
                    ReceiptId = doc.Id,
                    ReceiptLineId = item.ReceiptLineId,
                    ProductId = item.ProductId,
                    WarehouseId = item.WarehouseId,
                    DocDate = item.DocDate,
                    ExpectedDeliveryDate = item.ExpectedDeliveryDate,
                    Quantity = item.Quantity,
                    UnitId = item.UnitId,
                    Price = item.Price,
                    Amount = item.Amount,
                    Status = TransitStatus.InTransit,
                    CreatedAt = now
                });
            }
        }

        MarkPosted(doc, now);
    }

    private static int ResolveLotId(LotRef lotRef, IReadOnlyList<Lot> createdLots) => lotRef switch
    {
        LotRef.Existing existing => existing.Id,
        LotRef.New created => createdLots[created.Index].Id,
        _ => throw new DomainException("Неизвестная ссылка на партию.")
    };

    // ---------------------------------------------------------------- Общие помощники

    private static async Task<CatalogContext> LoadCatalogAsync(
        IWmsUnitOfWork uow, int warehouseId, CancellationToken ct)
    {
        var products = (await uow.Products.GetAllAsync(ct)).ToDictionary(p => p.Id);
        var units = (await uow.Units.GetAllAsync(ct)).ToDictionary(u => u.Id);
        _ = await uow.Warehouses.GetByIdAsync(warehouseId, ct)
            ?? throw new DomainException("Склад не найден.");
        return new CatalogContext(products, units);
    }

    private static async Task<List<LotStockSnapshot>> LoadWarehouseLotsAsync(
        IWmsUnitOfWork uow, int warehouseId, CancellationToken ct)
    {
        var balances = await uow.Lots.GetBalancesAsync(warehouseId, null, null, ct);
        return balances.Select(ToLotSnapshot).ToList();
    }

    private static LotStockSnapshot ToLotSnapshot(LotBalance b) => new(
        b.Lot.Id, b.Lot.ProductId, b.Lot.WarehouseId, b.Lot.DocDate,
        b.Lot.UnitCost, b.Lot.InitialQuantity, b.Quantity, b.Amount,
        b.DirectQuantity, b.NetConsumedQuantity);

    private static DocumentSnapshot ToSnapshot(Receipt d) => new(
        DocumentType.Receipt, d.Id, d.WarehouseId, d.DocDate, default,
        d.Lines.Select(PlainLine).ToList(),
        ReceiptKind: d.Kind, ExpectedDeliveryDate: d.ExpectedDeliveryDate);

    private static DocumentSnapshot ToSnapshot(Sale d) => new(
        DocumentType.Sale, d.Id, d.WarehouseId, d.DocDate, default,
        d.Lines.Select(l => new DocumentLineSnapshot(
            l.Id, l.ProductId, l.Quantity, l.UnitId, l.Price, l.Amount, l.ConversionFactor,
            l.LotId, l.Marketplace, l.ExternalOrderId, false)).ToList());

    private static DocumentSnapshot ToSnapshot(Issue d) => new(
        DocumentType.Issue, d.Id, d.WarehouseId, d.DocDate, default,
        d.Lines.Select(PlainLine).ToList());

    private static DocumentSnapshot ToSnapshot(Capitalization d) => new(
        DocumentType.Capitalization, d.Id, d.WarehouseId, d.DocDate, default,
        d.Lines.Select(l => new DocumentLineSnapshot(
            l.Id, l.ProductId, l.Quantity, l.UnitId, l.Price, l.Amount, l.ConversionFactor,
            l.LotId, null, null, l.ReturnToOriginalLot)).ToList());

    private static DocumentSnapshot ToSnapshot(WriteOff d) => new(
        DocumentType.WriteOff, d.Id, d.WarehouseId, d.DocDate, d.Reason,
        d.Lines.Select(PlainLine).ToList());

    private static DocumentSnapshot ToSnapshot(Transfer d) => new(
        DocumentType.Transfer, d.Id, d.WarehouseFromId, d.DocDate, default,
        d.Lines.Select(PlainLine).ToList(), d.WarehouseToId);

    private static DocumentLineSnapshot PlainLine(IDocumentLine l) => new(
        l.Id, l.ProductId, l.Quantity, l.UnitId, l.Price, l.Amount, l.ConversionFactor,
        l.LotId, null, null, false);

    private static void EnsureDraft(IDocument doc)
    {
        if (doc.Status != DocumentStatus.Draft)
            throw new DomainException("Провести можно только черновик: документ уже проведён.");
        if (doc.ReversedAt is not null)
            throw new DomainException("Документ сторнирован.");
    }

    private static void MarkPosted(IDocument doc, DateTimeOffset now)
    {
        doc.Status = DocumentStatus.Posted;
        doc.PostedAt = now;
    }
}
