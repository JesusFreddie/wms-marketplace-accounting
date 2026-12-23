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
                _ => throw new DomainException("Неизвестный тип документа.")
            };

            if (doc.Status != DocumentStatus.Posted)
                throw new DomainException("Сторнировать можно только проведённый документ.");
            if (doc.ReversedAt is not null)
                throw new DomainException("Документ уже сторнирован.");

            var movements = await uow.Movements.ListByDocumentAsync(type, documentId, ct);
            if (movements.Count == 0)
                throw new DomainException("У документа нет движений для сторнирования.");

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
                var balance = (await uow.Lots.GetBalancesAsync(lotId: lotId, ct: ct))
                    .FirstOrDefault(b => b.Lot.Id == lotId);
                if (balance is not null)
                    availableByLot[lotId] = balance.Quantity;
            }

            var now = _clock.UtcNow;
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

            doc.ReversedAt = now;

            await uow.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Result.Ok();
        }
        catch (DomainException ex)
        {
            return Result.Fail(ex.Message);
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
        d.Lines.Select(PlainLine).ToList());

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
