using Wms.Application.Abstractions;
using Wms.Application.Common;
using Wms.Application.Models;
using Wms.Domain.Entities;
using Wms.Domain.Enums;
using Wms.Domain.Rules;

namespace Wms.Application.Services;

/// <summary>Регистр затрат: добавление, проведение, сторно, список и итоги.</summary>
public sealed class ExpenseService
{
    private readonly IWmsUnitOfWorkFactory _uowFactory;
    private readonly IClock _clock;

    public ExpenseService(IWmsUnitOfWorkFactory uowFactory, IClock clock)
    {
        _uowFactory = uowFactory;
        _clock = clock;
    }

    // ---------------------------------------------------------------- Виды затрат

    /// <summary>Идемпотентно наполняет справочник видов затрат предустановленными значениями.</summary>
    public static async Task EnsureKindsAsync(IWmsUnitOfWork uow, CancellationToken ct = default)
    {
        var existing = await uow.ExpenseKinds.GetAllAsync(ct);
        var existingCodes = existing.Select(k => k.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = false;
        foreach (var def in ExpenseKindCatalog.All)
        {
            if (existingCodes.Contains(def.Code))
                continue;

            uow.ExpenseKinds.Add(new ExpenseKind
            {
                Id = existing.Any(k => k.Id == def.Id) ? 0 : def.Id,
                Code = def.Code,
                Name = def.Name,
                IsVariable = def.IsVariable,
                SortOrder = def.SortOrder
            });
            added = true;
        }

        if (added)
            await uow.SaveChangesAsync(ct);
    }

    public async Task<List<ExpenseKind>> GetKindsAsync(CancellationToken ct = default)
    {
        await using var uow = _uowFactory.Create();
        await EnsureKindsAsync(uow, ct);
        return await uow.ExpenseKinds.GetAllAsync(ct);
    }

    private static async Task<int> ResolveKindIdAsync(IWmsUnitOfWork uow, string code, CancellationToken ct)
    {
        await EnsureKindsAsync(uow, ct);
        var kind = await uow.ExpenseKinds.GetByCodeAsync(code, ct)
                   ?? throw new DomainException($"Вид затраты «{code}» не найден.");
        return kind.Id;
    }

    // ---------------------------------------------------------------- Создание и проведение

    public async Task<Result<int>> CreateAsync(ExpenseInput input, CancellationToken ct = default)
    {
        try
        {
            if (input is null)
                throw new DomainException("Не переданы данные затраты.");
            if (input.ExpenseDate == default)
                throw new DomainException("Укажите дату затраты.");
            if (input.Amount <= 0m)
                throw new DomainException("Сумма затраты должна быть больше нуля.");
            if (input.Amount > 1_000_000_000m)
                throw new DomainException("Сумма затраты слишком велика.");
            if (input.VatAmount is < 0m)
                throw new DomainException("Сумма НДС не может быть отрицательной.");

            var comment = string.IsNullOrWhiteSpace(input.Comment) ? null : input.Comment.Trim();
            if (comment is { Length: > 1000 })
                throw new DomainException("Комментарий не должен превышать 1000 символов.");
            var documentNumber = string.IsNullOrWhiteSpace(input.DocumentNumber) ? null : input.DocumentNumber.Trim();
            if (documentNumber is { Length: > 64 })
                throw new DomainException("Номер документа не должен превышать 64 символа.");
            var currency = string.IsNullOrWhiteSpace(input.Currency) ? "RUB" : input.Currency.Trim().ToUpperInvariant();
            if (currency.Length > 8)
                throw new DomainException("Код валюты не должен превышать 8 символов.");
            var externalKey = string.IsNullOrWhiteSpace(input.ExternalKey) ? null : input.ExternalKey.Trim();
            if (externalKey is { Length: > 200 })
                throw new DomainException("Внешний ключ не должен превышать 200 символов.");
            if (input.Marketplace is Marketplace mp && !Enum.IsDefined(typeof(Marketplace), mp))
                throw new DomainException("Некорректная площадка.");

            await using var uow = _uowFactory.Create();
            await using var tx = await uow.BeginTransactionAsync(ct);
            await EnsureKindsAsync(uow, ct);

            var kind = await uow.ExpenseKinds.GetByIdAsync(input.ExpenseKindId, ct)
                       ?? throw new DomainException("Выберите вид затраты.");

            if (input.SaleId is int saleId)
            {
                var sale = await uow.Sales.GetByIdAsync(saleId, ct)
                           ?? throw new DomainException("Продажа не найдена.");
                if (input.SaleLineId is int saleLineId && sale.Lines.All(l => l.Id != saleLineId))
                    throw new DomainException("Строка продажи не относится к выбранной продаже.");
            }
            else if (input.SaleLineId is not null)
            {
                throw new DomainException("Укажите продажу для привязки строки.");
            }

            if (input.ProductId is int productId)
                _ = await uow.Products.GetByIdAsync(productId, ct)
                    ?? throw new DomainException("Товар не найден.");
            if (input.WarehouseId is int warehouseId)
                _ = await uow.Warehouses.GetByIdAsync(warehouseId, ct)
                    ?? throw new DomainException("Склад не найден.");

            if (externalKey is not null &&
                await uow.Expenses.IsExternalKeyTakenAsync(externalKey, input.Marketplace, null, ct))
            {
                var existingAll = await uow.Expenses.GetAllAsync(ct);
                var existing = existingAll.FirstOrDefault(e =>
                    e.ExternalKey == externalKey && e.Marketplace == input.Marketplace);
                if (existing is not null)
                    return Result<int>.Ok(existing.Id);
            }

            var now = _clock.UtcNow;
            var entry = new ExpenseEntry
            {
                ExpenseKindId = kind.Id,
                ExpenseDate = input.ExpenseDate,
                Amount = input.Amount,
                VatAmount = input.VatAmount,
                Currency = currency,
                Marketplace = input.Marketplace,
                SaleId = input.SaleId,
                SaleLineId = input.SaleLineId,
                ProductId = input.ProductId,
                WarehouseId = input.WarehouseId,
                Period = input.ExpenseDate.ToString("yyyy-MM"),
                Source = input.Source,
                ExternalKey = externalKey,
                Comment = comment,
                DocumentNumber = documentNumber,
                Status = input.Post ? ExpenseStatus.Posted : ExpenseStatus.Draft,
                PostedAt = input.Post ? now : null,
                CreatedAt = now
            };
            uow.Expenses.Add(entry);
            await uow.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Result<int>.Ok(entry.Id);
        }
        catch (DomainException ex)
        {
            return Result<int>.Fail(ex.Message);
        }
    }

    public async Task<Result> PostDraftAsync(int entryId, CancellationToken ct = default)
    {
        try
        {
            await using var uow = _uowFactory.Create();
            await using var tx = await uow.BeginTransactionAsync(ct);
            var entry = await uow.Expenses.GetByIdAsync(entryId, ct)
                        ?? throw new DomainException("Запись затраты не найдена.");
            if (entry.Status == ExpenseStatus.Posted)
                throw new DomainException("Запись уже проведена.");
            if (entry.IsReversal)
                throw new DomainException("Сторно-запись нельзя провести повторно.");
            entry.Status = ExpenseStatus.Posted;
            entry.PostedAt = _clock.UtcNow;
            await uow.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Result.Ok();
        }
        catch (DomainException ex)
        {
            return Result.Fail(ex.Message);
        }
    }

    // ---------------------------------------------------------------- Сторно

    public async Task<Result<int>> ReverseAsync(int entryId, CancellationToken ct = default)
    {
        try
        {
            await using var uow = _uowFactory.Create();
            await using var tx = await uow.BeginTransactionAsync(ct);
            var entry = await uow.Expenses.GetByIdAsync(entryId, ct)
                        ?? throw new DomainException("Запись затраты не найдена.");
            if (entry.Status != ExpenseStatus.Posted)
                throw new DomainException("Сторнировать можно только проведённую запись.");
            if (entry.IsReversal)
                throw new DomainException("Сторно-запись нельзя сторнировать повторно.");

            var all = await uow.Expenses.GetAllAsync(ct);
            if (all.Any(e => e.ReversalOfEntryId == entry.Id))
                throw new DomainException("Запись уже сторнирована.");

            var now = _clock.UtcNow;
            var reversal = BuildReversal(entry, now, $"Сторно записи #{entry.Id}");
            uow.Expenses.Add(reversal);
            await uow.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Result<int>.Ok(reversal.Id);
        }
        catch (DomainException ex)
        {
            return Result<int>.Fail(ex.Message);
        }
    }

    private static ExpenseEntry BuildReversal(ExpenseEntry original, DateTimeOffset now, string? comment)
    {
        return new ExpenseEntry
        {
            ExpenseKindId = original.ExpenseKindId,
            ExpenseDate = original.ExpenseDate,
            Amount = -original.Amount,
            VatAmount = original.VatAmount is decimal vat ? -vat : null,
            Currency = original.Currency,
            Marketplace = original.Marketplace,
            SaleId = original.SaleId,
            SaleLineId = original.SaleLineId,
            ProductId = original.ProductId,
            WarehouseId = original.WarehouseId,
            Period = original.Period,
            Source = original.Source,
            ExternalKey = null,
            Comment = comment,
            DocumentNumber = original.DocumentNumber,
            Status = ExpenseStatus.Posted,
            PostedAt = now,
            CreatedAt = now,
            ReversalOfEntryId = original.Id
        };
    }

    // ---------------------------------------------------------------- Список и итоги

    public async Task<ExpenseListResult> ListAsync(ExpenseFilter? filter = null, CancellationToken ct = default)
    {
        filter ??= new ExpenseFilter();
        await using var uow = _uowFactory.Create();
        await EnsureKindsAsync(uow, ct);

        var entries = await uow.Expenses.GetAllAsync(ct);
        var products = (await uow.Products.GetAllAsync(ct)).ToDictionary(p => p.Id);
        var warehouses = (await uow.Warehouses.GetAllAsync(ct)).ToDictionary(w => w.Id);

        var reversedIds = entries
            .Where(e => e.ReversalOfEntryId is int)
            .Select(e => e.ReversalOfEntryId!.Value)
            .ToHashSet();

        IEnumerable<ExpenseEntry> query = entries;
        if (filter.From is DateOnly from) query = query.Where(e => e.ExpenseDate >= from);
        if (filter.To is DateOnly to) query = query.Where(e => e.ExpenseDate <= to);
        if (filter.KindIds is { Count: > 0 }) query = query.Where(e => filter.KindIds.Contains(e.ExpenseKindId));
        if (filter.Marketplace is Marketplace mp) query = query.Where(e => e.Marketplace == mp);
        if (filter.HasMarketplace is bool hasMp) query = query.Where(e => (e.Marketplace != null) == hasMp);
        if (filter.OnlyPosted) query = query.Where(e => e.Status == ExpenseStatus.Posted);
        if (filter.SaleId is int saleIdFilter) query = query.Where(e => e.SaleId == saleIdFilter);
        var search = filter.Search?.Trim();
        if (!string.IsNullOrEmpty(search))
        {
            query = query.Where(e =>
                (e.Comment?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (e.DocumentNumber?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (e.Kind?.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        var rows = query
            .OrderByDescending(e => e.ExpenseDate)
            .ThenByDescending(e => e.Id)
            .Select(e =>
            {
                var product = e.ProductId is int pid ? products.GetValueOrDefault(pid) : null;
                var warehouse = e.WarehouseId is int wid ? warehouses.GetValueOrDefault(wid) : null;
                return new ExpenseRow
                {
                    Id = e.Id,
                    ExpenseDate = e.ExpenseDate,
                    Period = e.Period,
                    ExpenseKindId = e.ExpenseKindId,
                    KindCode = e.Kind?.Code ?? string.Empty,
                    KindName = e.Kind?.Name ?? $"Вид #{e.ExpenseKindId}",
                    IsVariable = e.Kind?.IsVariable ?? false,
                    Marketplace = e.Marketplace,
                    Amount = e.Amount,
                    VatAmount = e.VatAmount,
                    Currency = e.Currency,
                    Status = e.Status,
                    Source = e.Source,
                    SaleId = e.SaleId,
                    SaleLineId = e.SaleLineId,
                    ProductId = e.ProductId,
                    ProductSku = product?.Sku,
                    ProductName = product?.Name,
                    WarehouseId = e.WarehouseId,
                    WarehouseName = warehouse?.Name,
                    DocumentNumber = e.DocumentNumber,
                    Comment = e.Comment,
                    ExternalKey = e.ExternalKey,
                    ReversalOfEntryId = e.ReversalOfEntryId,
                    CreatedAt = e.CreatedAt,
                    PostedAt = e.PostedAt,
                    IsReversed = reversedIds.Contains(e.Id)
                };
            })
            .ToList();

        var posted = rows.Where(r => r.Status == ExpenseStatus.Posted).ToList();
        return new ExpenseListResult
        {
            Rows = rows,
            Total = posted.Sum(r => r.Amount),
            ReversalTotal = posted.Where(r => r.IsReversal).Sum(r => r.Amount),
            ByKind = posted
                .GroupBy(r => new { r.ExpenseKindId, r.KindCode, r.KindName, r.IsVariable })
                .Select(g => new ExpenseKindTotal
                {
                    ExpenseKindId = g.Key.ExpenseKindId,
                    Code = g.Key.KindCode,
                    Name = g.Key.KindName,
                    IsVariable = g.Key.IsVariable,
                    Amount = g.Sum(x => x.Amount)
                })
                .OrderByDescending(x => x.Amount)
                .ToList()
        };
    }

    // ---------------------------------------------------------------- Затраты из формы реализации

    /// <summary>
    /// Синхронизирует удержания проведённой реализации с регистром затрат.
    /// Повторное сохранение тех же сумм ничего не меняет; изменение суммы — сторно и новая запись.
    /// </summary>
    public async Task<Result> SaveSaleChargesAsync(
        int saleId,
        decimal? commissionAmount,
        decimal? logisticsAmount,
        Marketplace? marketplace,
        string? externalOrderId,
        CancellationToken ct = default)
    {
        try
        {
            if (commissionAmount is < 0m)
                throw new DomainException("Комиссия не может быть отрицательной.");
            if (logisticsAmount is < 0m)
                throw new DomainException("Логистика не может быть отрицательной.");

            await using var uow = _uowFactory.Create();
            await using var tx = await uow.BeginTransactionAsync(ct);
            var sale = await uow.Sales.GetByIdAsync(saleId, ct)
                       ?? throw new DomainException("Реализация не найдена.");
            if (sale.Status != DocumentStatus.Posted)
                throw new DomainException("Удержания проводятся только для проведённой реализации.");
            if (sale.ReversedAt is not null)
                throw new DomainException("Реализация сторнирована.");

            sale.CommissionAmount = commissionAmount;
            sale.LogisticsAmount = logisticsAmount;
            if (marketplace is not null)
                sale.Marketplace = marketplace;
            if (externalOrderId is not null)
                sale.ExternalOrderId = string.IsNullOrWhiteSpace(externalOrderId) ? null : externalOrderId.Trim();

            await SyncSaleExpensesAsync(uow, sale, _clock.UtcNow, ct);
            await uow.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Result.Ok();
        }
        catch (DomainException ex)
        {
            return Result.Fail(ex.Message);
        }
    }

    /// <summary>Создаёт/обновляет затраты по удержаниям реализации в текущей единице работы.</summary>
    public static async Task SyncSaleExpensesAsync(
        IWmsUnitOfWork uow, Sale sale, DateTimeOffset now, CancellationToken ct = default)
    {
        await EnsureKindsAsync(uow, ct);
        var commissionKind = await uow.ExpenseKinds.GetByCodeAsync(ExpenseKindCatalog.Commission, ct)
                             ?? throw new DomainException("Вид затраты «Комиссия» не найден.");
        var logisticsKind = await uow.ExpenseKinds.GetByCodeAsync(ExpenseKindCatalog.Logistics, ct)
                            ?? throw new DomainException("Вид затраты «Логистика» не найден.");

        await SyncKindAsync(uow, sale, commissionKind.Id, "commission",
            sale.CommissionAmount ?? 0m, now, ct);
        await SyncKindAsync(uow, sale, logisticsKind.Id, "logistics",
            sale.LogisticsAmount ?? 0m, now, ct);
    }

    private static async Task SyncKindAsync(
        IWmsUnitOfWork uow,
        Sale sale,
        int kindId,
        string suffix,
        decimal amount,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var saleEntries = await uow.Expenses.ListBySaleAsync(sale.Id, ct);
        var reversedIds = new HashSet<int>();
        // Все записи в БД, чтобы корректно определить сторнированные.
        var all = await uow.Expenses.GetAllAsync(ct);
        foreach (var e in all.Where(e => e.ReversalOfEntryId is int))
            reversedIds.Add(e.ReversalOfEntryId!.Value);

        var active = saleEntries
            .Where(e => e.ExpenseKindId == kindId &&
                        e.Source == ExpenseSource.SaleForm &&
                        e.ReversalOfEntryId is null &&
                        e.Status == ExpenseStatus.Posted &&
                        !reversedIds.Contains(e.Id))
            .OrderByDescending(e => e.Id)
            .FirstOrDefault();

        var marketplace = EffectiveMarketplace(sale);

        if (amount <= 0m)
        {
            if (active is not null)
                uow.Expenses.Add(BuildReversal(active, now, $"Сторно удержания по реализации №{sale.Number}"));
            return;
        }

        if (active is not null &&
            active.Amount == amount &&
            active.Marketplace == marketplace &&
            active.ExpenseDate == sale.DocDate)
        {
            return;
        }

        if (active is not null)
            uow.Expenses.Add(BuildReversal(active, now, $"Сторно удержания по реализации №{sale.Number}"));

        var baseKey = $"sale:{sale.Id}:{suffix}";
        var key = baseKey;
        var revision = 1;
        while (await uow.Expenses.IsExternalKeyTakenAsync(key, marketplace, null, ct))
        {
            revision++;
            key = $"{baseKey}#{revision}";
        }

        uow.Expenses.Add(new ExpenseEntry
        {
            ExpenseKindId = kindId,
            ExpenseDate = sale.DocDate,
            Amount = amount,
            Currency = "RUB",
            Marketplace = marketplace,
            SaleId = sale.Id,
            Period = sale.DocDate.ToString("yyyy-MM"),
            Source = ExpenseSource.SaleForm,
            ExternalKey = key,
            Comment = $"Удержание площадки по реализации №{sale.Number}",
            Status = ExpenseStatus.Posted,
            PostedAt = now,
            CreatedAt = now
        });
    }

    /// <summary>Сторно реализации автоматически сторнирует её активные затраты.</summary>
    public static async Task ReverseSaleExpensesAsync(
        IWmsUnitOfWork uow, Sale sale, DateTimeOffset now, CancellationToken ct = default)
    {
        var all = await uow.Expenses.GetAllAsync(ct);
        var reversedIds = all
            .Where(e => e.ReversalOfEntryId is int)
            .Select(e => e.ReversalOfEntryId!.Value)
            .ToHashSet();

        var active = all
            .Where(e => e.SaleId == sale.Id &&
                        e.ReversalOfEntryId is null &&
                        e.Status == ExpenseStatus.Posted &&
                        !reversedIds.Contains(e.Id))
            .ToList();

        foreach (var entry in active)
        {
            var tracked = await uow.Expenses.GetByIdAsync(entry.Id, ct);
            if (tracked is null) continue;
            uow.Expenses.Add(BuildReversal(tracked, now, $"Сторно реализации №{sale.Number}"));
        }
    }

    private static Marketplace? EffectiveMarketplace(Sale sale)
    {
        if (sale.Marketplace is Marketplace header)
            return header;
        var lineMarketplaces = sale.Lines
            .Select(l => l.Marketplace)
            .Distinct()
            .ToList();
        return lineMarketplaces.Count == 1 ? lineMarketplaces[0] : null;
    }
}
