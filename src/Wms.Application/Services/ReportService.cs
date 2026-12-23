using System.Globalization;
using Wms.Application.Abstractions;
using Wms.Application.Models;
using Wms.Domain.Entities;
using Wms.Domain.Enums;
using Wms.Domain.Rules;

namespace Wms.Application.Services;

/// <summary>
/// Отчёты, дашборд и детализация показателей до операций.
/// Все суммы считаются по регистру движений; выручка — по проведённым не сторнированным реализациям.
/// </summary>
public sealed class ReportService
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");
    private readonly IWmsUnitOfWorkFactory _uowFactory;

    public ReportService(IWmsUnitOfWorkFactory uowFactory)
    {
        _uowFactory = uowFactory;
    }

    private sealed class Lookups
    {
        public Dictionary<int, Warehouse> Warehouses { get; init; } = new();
        public Dictionary<int, Product> Products { get; init; } = new();
        public Dictionary<int, Unit> Units { get; init; } = new();

        public string WarehouseName(int id) =>
            Warehouses.TryGetValue(id, out var w) ? w.Name : $"Склад #{id}";

        public Product? Product(int id) => Products.GetValueOrDefault(id);

        public Unit? UnitFor(Product? product, int fallbackUnitId)
        {
            var unitId = product?.UnitId ?? fallbackUnitId;
            return Units.GetValueOrDefault(unitId);
        }
    }

    // ---------------------------------------------------------------- Дашборд

    public async Task<DashboardData> GetDashboardAsync(
        DateOnly from, DateOnly to, int? warehouseId, CancellationToken ct = default)
    {
        if (from > to)
            (from, to) = (to, from);

        await using var uow = _uowFactory.Create();
        var lookups = await LoadLookupsAsync(uow, ct);

        var warehouseLabel = warehouseId is int wid
            ? lookups.WarehouseName(wid)
            : "Все склады";

        var sales = await uow.Sales.GetAllAsync(ct);
        var movementsTo = await uow.Movements.ListAsync(
            new StockMovementFilter(To: to, WarehouseId: warehouseId), ct);
        var periodMovements = movementsTo.Where(m => m.DocDate >= from).ToList();

        var activeSales = sales
            .Where(s => s.Status == DocumentStatus.Posted &&
                        s.ReversedAt is null &&
                        s.DocDate >= from && s.DocDate <= to &&
                        (warehouseId is null || s.WarehouseId == warehouseId))
            .ToList();

        var revenue = activeSales.Sum(s => s.Lines.Sum(l => l.Amount));
        var cogs = -periodMovements.Where(m => m.DocType == DocumentType.Sale).Sum(m => m.Amount);
        var grossProfit = revenue - cogs;
        var margin = revenue == 0m ? 0m : grossProfit / revenue * 100m;

        var data = new DashboardData
        {
            From = from,
            To = to,
            WarehouseId = warehouseId,
            WarehouseLabel = warehouseLabel,
            Revenue = revenue,
            Cogs = cogs,
            GrossProfit = grossProfit,
            MarginPercent = margin,
            WriteOffCost = -periodMovements.Where(m => m.DocType == DocumentType.WriteOff).Sum(m => m.Amount),
            IssueCost = -periodMovements.Where(m => m.DocType == DocumentType.Issue).Sum(m => m.Amount),
            CapitalizationAmount = periodMovements.Where(m => m.DocType == DocumentType.Capitalization).Sum(m => m.Amount),
            ReceiptAmount = periodMovements.Where(m => m.DocType == DocumentType.Receipt).Sum(m => m.Amount),
            InventoryQuantity = movementsTo.Sum(m => m.Quantity),
            InventoryValue = movementsTo.Sum(m => m.Amount)
        };

        // Динамика по дням / неделям / месяцам.
        var buckets = BuildBuckets(from, to, out var granularity);
        data.ChartTitle = "Выручка, себестоимость и валовая прибыль";
        data.ChartSubtitle = $"{granularity} · {from.ToString("dd.MM.yyyy", Ru)} — {to.ToString("dd.MM.yyyy", Ru)}";

        foreach (var bucket in buckets)
        {
            var bucketRevenue = activeSales
                .Where(s => s.DocDate >= bucket.From && s.DocDate <= bucket.To)
                .Sum(s => s.Lines.Sum(l => l.Amount));
            var bucketCogs = -periodMovements
                .Where(m => m.DocType == DocumentType.Sale && m.DocDate >= bucket.From && m.DocDate <= bucket.To)
                .Sum(m => m.Amount);

            data.Chart.Add(new ChartPoint
            {
                From = bucket.From,
                To = bucket.To,
                Label = bucket.Label,
                FullLabel = bucket.FullLabel,
                Revenue = bucketRevenue,
                Cogs = bucketCogs,
                GrossProfit = bucketRevenue - bucketCogs
            });
        }

        // Стоимость запасов по складам на конец периода.
        data.WarehouseStocks = movementsTo
            .GroupBy(m => m.WarehouseId)
            .Select(g => new WarehouseStockItem
            {
                WarehouseId = g.Key,
                WarehouseName = lookups.WarehouseName(g.Key),
                Quantity = g.Sum(m => m.Quantity),
                Amount = g.Sum(m => m.Amount)
            })
            .Where(x => x.Amount != 0m || x.Quantity != 0m)
            .OrderByDescending(x => x.Amount)
            .ToList();

        return data;
    }

    private static List<Bucket> BuildBuckets(DateOnly from, DateOnly to, out string granularity)
    {
        var span = to.DayNumber - from.DayNumber + 1;
        var result = new List<Bucket>();

        if (span <= 45)
        {
            granularity = "по дням";
            for (var d = from; d <= to; d = d.AddDays(1))
            {
                result.Add(new Bucket(d, d,
                    d.ToString("dd.MM", Ru),
                    d.ToString("dd.MM.yyyy", Ru)));
            }
        }
        else if (span <= 240)
        {
            granularity = "по неделям";
            var start = from;
            while (start <= to)
            {
                var end = start.AddDays(6);
                if (end > to) end = to;
                result.Add(new Bucket(start, end,
                    start.ToString("dd.MM", Ru),
                    $"{start.ToString("dd.MM.yyyy", Ru)} — {end.ToString("dd.MM.yyyy", Ru)}"));
                start = end.AddDays(1);
            }
        }
        else
        {
            granularity = "по месяцам";
            var monthStart = new DateOnly(from.Year, from.Month, 1);
            while (monthStart <= to)
            {
                var monthEnd = new DateOnly(monthStart.Year, monthStart.Month,
                    DateTime.DaysInMonth(monthStart.Year, monthStart.Month));
                var start = monthStart < from ? from : monthStart;
                var end = monthEnd > to ? to : monthEnd;
                result.Add(new Bucket(start, end,
                    monthStart.ToString("MMM yy", Ru),
                    monthStart.ToString("MMMM yyyy", Ru)));
                monthStart = monthStart.AddMonths(1);
            }
        }

        return result;
    }

    private sealed record Bucket(DateOnly From, DateOnly To, string Label, string FullLabel);

    // ---------------------------------------------------------------- Детализация показателей

    public async Task<DrilldownResult> GetDrilldownAsync(
        string metric, DateOnly from, DateOnly to, int? warehouseId, CancellationToken ct = default)
    {
        if (from > to)
            (from, to) = (to, from);

        return metric switch
        {
            DrilldownMetrics.Revenue => await GetSalesDrilldownAsync(
                DrilldownMetrics.Revenue, from, to, warehouseId, ct),
            DrilldownMetrics.GrossProfit => await GetSalesDrilldownAsync(
                DrilldownMetrics.GrossProfit, from, to, warehouseId, ct),
            DrilldownMetrics.Margin => await GetSalesDrilldownAsync(
                DrilldownMetrics.Margin, from, to, warehouseId, ct),
            DrilldownMetrics.Cogs => await GetCogsDrilldownAsync(from, to, warehouseId, ct),
            DrilldownMetrics.InventoryValue => await GetInventoryDrilldownAsync(
                DrilldownMetrics.InventoryValue, from, to, warehouseId, ct),
            DrilldownMetrics.InventoryQuantity => await GetInventoryDrilldownAsync(
                DrilldownMetrics.InventoryQuantity, from, to, warehouseId, ct),
            DrilldownMetrics.WriteOff => await GetFlowDrilldownAsync(
                DrilldownMetrics.WriteOff, DocumentType.WriteOff, from, to, warehouseId, ct),
            DrilldownMetrics.Issue => await GetFlowDrilldownAsync(
                DrilldownMetrics.Issue, DocumentType.Issue, from, to, warehouseId, ct),
            DrilldownMetrics.Capitalization => await GetFlowDrilldownAsync(
                DrilldownMetrics.Capitalization, DocumentType.Capitalization, from, to, warehouseId, ct),
            DrilldownMetrics.Receipts => await GetFlowDrilldownAsync(
                DrilldownMetrics.Receipts, DocumentType.Receipt, from, to, warehouseId, ct),
            _ => throw new DomainException("Неизвестный показатель дашборда.")
        };
    }

    private async Task<DrilldownResult> GetSalesDrilldownAsync(
        string metric, DateOnly from, DateOnly to, int? warehouseId, CancellationToken ct)
    {
        await using var uow = _uowFactory.Create();
        var lookups = await LoadLookupsAsync(uow, ct);

        var activeSales = (await uow.Sales.GetAllAsync(ct))
            .Where(s => s.Status == DocumentStatus.Posted &&
                        s.ReversedAt is null &&
                        s.DocDate >= from && s.DocDate <= to &&
                        (warehouseId is null || s.WarehouseId == warehouseId))
            .OrderBy(s => s.DocDate).ThenBy(s => s.Id)
            .ToList();

        Dictionary<(int SaleId, int LineId), decimal>? costByLine = null;
        if (metric != DrilldownMetrics.Revenue)
        {
            var movements = await uow.Movements.ListAsync(
                new StockMovementFilter(
                    From: from, To: to, WarehouseId: warehouseId, DocType: DocumentType.Sale), ct);

            costByLine = movements
                .Where(m => !m.IsReversal)
                .GroupBy(m => (m.DocumentId, m.DocLineId))
                .ToDictionary(g => g.Key, g => -g.Sum(m => m.Amount));
        }

        var result = new DrilldownResult
        {
            Metric = metric,
            From = from,
            To = to,
            Title = metric switch
            {
                DrilldownMetrics.Revenue => "Выручка",
                DrilldownMetrics.GrossProfit => "Валовая прибыль",
                _ => "Маржинальность"
            },
            Description = metric switch
            {
                DrilldownMetrics.Revenue =>
                    "Сумма строк проведённых и не сторнированных реализаций за период. Каждая строка — операция продажи.",
                DrilldownMetrics.GrossProfit =>
                    "Выручка минус себестоимость продаж по FIFO. Детализация по строкам реализаций.",
                _ =>
                    "Валовая прибыль / выручка × 100 %. В таблице — маржа каждой строки продажи, итог — по периоду."
            },
            TotalIsPercent = metric == DrilldownMetrics.Margin,
            TotalNote = metric == DrilldownMetrics.Margin ? "%" : "₽",
            ShowProfitColumns = metric != DrilldownMetrics.Revenue
        };

        decimal totalRevenue = 0m;
        decimal totalCost = 0m;

        foreach (var sale in activeSales)
        {
            foreach (var line in sale.Lines.OrderBy(l => l.Id))
            {
                var product = lookups.Product(line.ProductId);
                var unit = lookups.UnitFor(product, line.UnitId);
                var revenue = line.Amount;
                var cost = costByLine is null ? 0m : costByLine.GetValueOrDefault((sale.Id, line.Id), 0m);
                var profit = revenue - cost;
                var margin = revenue == 0m ? 0m : profit / revenue * 100m;

                totalRevenue += revenue;
                totalCost += cost;

                var note = line.ExternalOrderId is not null
                    ? $"{line.Marketplace?.ToTitle()} №{line.ExternalOrderId}"
                    : null;

                var row = new DrilldownRow
                {
                    DocDate = sale.DocDate,
                    DocType = DocumentType.Sale,
                    DocumentId = sale.Id,
                    DocumentNumber = sale.Number,
                    WarehouseName = lookups.WarehouseName(sale.WarehouseId),
                    ProductName = product?.Name ?? $"Товар #{line.ProductId}",
                    Sku = product?.Sku ?? string.Empty,
                    UnitShortName = unit?.ShortName ?? string.Empty,
                    Operation = "Продажа",
                    Quantity = line.Quantity,
                    Amount = metric == DrilldownMetrics.Revenue ? revenue : profit,
                    Note = note
                };

                if (metric != DrilldownMetrics.Revenue)
                {
                    row.Revenue = revenue;
                    row.Cost = cost;
                    row.Profit = profit;
                    row.MarginPercent = margin;
                }

                result.Rows.Add(row);
            }
        }

        result.Total = metric switch
        {
            DrilldownMetrics.Revenue => totalRevenue,
            DrilldownMetrics.GrossProfit => totalRevenue - totalCost,
            _ => totalRevenue == 0m ? 0m : (totalRevenue - totalCost) / totalRevenue * 100m
        };

        return result;
    }

    private async Task<DrilldownResult> GetCogsDrilldownAsync(
        DateOnly from, DateOnly to, int? warehouseId, CancellationToken ct)
    {
        await using var uow = _uowFactory.Create();
        var lookups = await LoadLookupsAsync(uow, ct);

        var activeSales = (await uow.Sales.GetAllAsync(ct))
            .Where(s => s.Status == DocumentStatus.Posted &&
                        s.ReversedAt is null &&
                        s.DocDate >= from && s.DocDate <= to &&
                        (warehouseId is null || s.WarehouseId == warehouseId))
            .OrderBy(s => s.DocDate).ThenBy(s => s.Id)
            .ToList();
        var salesById = activeSales.ToDictionary(s => s.Id);

        var movements = await uow.Movements.ListAsync(
            new StockMovementFilter(
                From: from, To: to, WarehouseId: warehouseId, DocType: DocumentType.Sale), ct);

        var result = new DrilldownResult
        {
            Metric = DrilldownMetrics.Cogs,
            From = from,
            To = to,
            Title = "Себестоимость продаж",
            Description =
                "Себестоимость проданного товара, списанная по FIFO. Каждая строка — доля конкретной партии в расходном движении.",
            TotalNote = "₽"
        };

        foreach (var movement in movements
                     .Where(m => !m.IsReversal && salesById.ContainsKey(m.DocumentId))
                     .OrderBy(m => m.DocDate).ThenBy(m => m.DocumentId).ThenBy(m => m.DocLineId))
        {
            var sale = salesById[movement.DocumentId];
            var product = lookups.Product(movement.ProductId);
            var unit = lookups.UnitFor(product, 0);

            if (movement.Consumptions.Count == 0)
            {
                result.Rows.Add(new DrilldownRow
                {
                    DocDate = movement.DocDate,
                    DocType = DocumentType.Sale,
                    DocumentId = sale.Id,
                    DocumentNumber = sale.Number,
                    WarehouseName = lookups.WarehouseName(movement.WarehouseId),
                    ProductName = product?.Name ?? $"Товар #{movement.ProductId}",
                    Sku = product?.Sku ?? string.Empty,
                    UnitShortName = unit?.ShortName ?? string.Empty,
                    Operation = "Списание по FIFO",
                    Quantity = -movement.Quantity,
                    Amount = -movement.Amount
                });
                continue;
            }

            foreach (var c in movement.Consumptions.OrderBy(c => c.Id))
            {
                result.Rows.Add(new DrilldownRow
                {
                    DocDate = movement.DocDate,
                    DocType = DocumentType.Sale,
                    DocumentId = sale.Id,
                    DocumentNumber = sale.Number,
                    WarehouseName = lookups.WarehouseName(movement.WarehouseId),
                    ProductName = product?.Name ?? $"Товар #{movement.ProductId}",
                    Sku = product?.Sku ?? string.Empty,
                    UnitShortName = unit?.ShortName ?? string.Empty,
                    Operation = "Списание по FIFO",
                    Quantity = c.Quantity,
                    Amount = c.Amount,
                    Note = $"Партия #{c.LotId} · цена {c.UnitCost.ToString("0.##", Ru)} ₽",
                    LotId = c.LotId
                });
            }
        }

        result.Total = result.Rows.Sum(r => r.Amount);
        return result;
    }

    private async Task<DrilldownResult> GetInventoryDrilldownAsync(
        string metric, DateOnly from, DateOnly to, int? warehouseId, CancellationToken ct)
    {
        await using var uow = _uowFactory.Create();
        var lookups = await LoadLookupsAsync(uow, ct);

        // Остаток на конец даты To: все движения до To включительно, начало периода не ограничивает.
        var movements = await uow.Movements.ListAsync(
            new StockMovementFilter(To: to, WarehouseId: warehouseId), ct);

        var numbers = await LoadDocumentNumbersAsync(
            uow, movements.Select(m => m.DocType), ct);

        var isValue = metric == DrilldownMetrics.InventoryValue;
        var result = new DrilldownResult
        {
            Metric = metric,
            From = from,
            To = to,
            Title = isValue ? "Стоимость запасов" : "Количество запасов",
            Description = isValue
                ? "Стоимость запасов на конец выбранной даты (все движения до неё включительно). Каждая строка — движение регистра."
                : "Количество запасов в единицах хранения на конец выбранной даты (все движения до неё включительно). Каждая строка — движение регистра.",
            TotalNote = isValue ? "₽" : "ед. хранения"
        };

        foreach (var m in movements.OrderBy(m => m.DocDate).ThenBy(m => m.Id))
        {
            var product = lookups.Product(m.ProductId);
            var unit = lookups.UnitFor(product, 0);
            result.Rows.Add(new DrilldownRow
            {
                DocDate = m.DocDate,
                DocType = m.DocType,
                DocumentId = m.DocumentId,
                DocumentNumber = numbers.GetValueOrDefault((m.DocType, m.DocumentId)),
                WarehouseName = lookups.WarehouseName(m.WarehouseId),
                ProductName = product?.Name ?? $"Товар #{m.ProductId}",
                Sku = product?.Sku ?? string.Empty,
                UnitShortName = unit?.ShortName ?? string.Empty,
                Operation = m.DocType.ToTitle() + (m.IsReversal ? " · сторно" : string.Empty),
                Quantity = m.Quantity,
                Amount = m.Amount,
                Note = m.LotId is int lotId ? $"Партия #{lotId}" : null,
                LotId = m.LotId
            });
        }

        result.Total = isValue
            ? result.Rows.Sum(r => r.Amount)
            : result.Rows.Sum(r => r.Quantity);
        return result;
    }

    private async Task<DrilldownResult> GetFlowDrilldownAsync(
        string metric, DocumentType docType, DateOnly from, DateOnly to, int? warehouseId, CancellationToken ct)
    {
        await using var uow = _uowFactory.Create();
        var lookups = await LoadLookupsAsync(uow, ct);

        var movements = await uow.Movements.ListAsync(
            new StockMovementFilter(
                From: from, To: to, WarehouseId: warehouseId, DocType: docType), ct);

        var numbers = await LoadDocumentNumbersAsync(uow, new[] { docType }, ct);

        var writeOffs = new Dictionary<int, WriteOff>();
        var capLines = new Dictionary<int, CapitalizationLine>();
        if (docType == DocumentType.WriteOff)
        {
            foreach (var doc in await uow.WriteOffs.GetAllAsync(ct))
                writeOffs[doc.Id] = doc;
        }
        else if (docType == DocumentType.Capitalization)
        {
            foreach (var doc in await uow.Capitalizations.GetAllAsync(ct))
            {
                foreach (var line in doc.Lines)
                    capLines[line.Id] = line;
            }
        }

        var isOutflow = docType is DocumentType.WriteOff or DocumentType.Issue;
        var title = metric switch
        {
            DrilldownMetrics.WriteOff => "Списания",
            DrilldownMetrics.Issue => "Прочие выбытия",
            DrilldownMetrics.Capitalization => "Оприходования",
            _ => "Поступления (приход)"
        };
        var description = metric switch
        {
            DrilldownMetrics.WriteOff =>
                "Стоимость списаний по FIFO за период (недостачи, бой, брак, порча, хознужды). Сторно уменьшает итог.",
            DrilldownMetrics.Issue =>
                "Стоимость выбытий без выручки по FIFO за период. Сторно уменьшает итог.",
            DrilldownMetrics.Capitalization =>
                "Стоимость оприходований за период: новые партии и возвраты в исходные партии. Сторно уменьшает итог.",
            _ =>
                "Стоимость поступившего товара (новые партии) за период. Сторно уменьшает итог."
        };

        var result = new DrilldownResult
        {
            Metric = metric,
            From = from,
            To = to,
            Title = title,
            Description = description,
            TotalNote = "₽"
        };

        string baseOperation = docType switch
        {
            DocumentType.WriteOff => "Списание",
            DocumentType.Issue => "Расход",
            DocumentType.Capitalization => "Оприходование",
            _ => "Приход"
        };

        foreach (var m in movements.OrderBy(m => m.DocDate).ThenBy(m => m.Id))
        {
            var product = lookups.Product(m.ProductId);
            var unit = lookups.UnitFor(product, 0);
            var sign = isOutflow ? -1m : 1m;

            string? note = docType switch
            {
                DocumentType.Receipt => m.LotId is int lotId ? $"Партия #{lotId}" : null,
                DocumentType.WriteOff => writeOffs.TryGetValue(m.DocumentId, out var wo)
                    ? $"Причина: {wo.Reason.ToTitle()}"
                    : null,
                DocumentType.Capitalization => BuildCapitalizationNote(m, capLines),
                _ => null
            };

            result.Rows.Add(new DrilldownRow
            {
                DocDate = m.DocDate,
                DocType = m.DocType,
                DocumentId = m.DocumentId,
                DocumentNumber = numbers.GetValueOrDefault((m.DocType, m.DocumentId)),
                WarehouseName = lookups.WarehouseName(m.WarehouseId),
                ProductName = product?.Name ?? $"Товар #{m.ProductId}",
                Sku = product?.Sku ?? string.Empty,
                UnitShortName = unit?.ShortName ?? string.Empty,
                Operation = baseOperation + (m.IsReversal ? " · сторно" : string.Empty),
                Quantity = sign * m.Quantity,
                Amount = sign * m.Amount,
                Note = note,
                LotId = m.LotId
            });
        }

        result.Total = result.Rows.Sum(r => r.Amount);
        return result;
    }

    private static string? BuildCapitalizationNote(
        StockMovement m, IReadOnlyDictionary<int, CapitalizationLine> capLines)
    {
        if (!capLines.TryGetValue(m.DocLineId, out var line))
            return m.LotId is int id ? $"Партия #{id}" : null;

        var kind = line.ReturnToOriginalLot ? "Возврат в партию" : "Новая партия";
        return m.LotId is int lotId ? $"{kind} #{lotId}" : kind;
    }

    // ---------------------------------------------------------------- Остатки, партии, движения

    public async Task<List<StockRow>> GetStockAsync(int? warehouseId = null, CancellationToken ct = default)
    {
        await using var uow = _uowFactory.Create();
        var lookups = await LoadLookupsAsync(uow, ct);
        var movements = await uow.Movements.ListAsync(
            new StockMovementFilter(WarehouseId: warehouseId), ct);

        return movements
            .GroupBy(m => (m.WarehouseId, m.ProductId))
            .Select(g =>
            {
                var product = lookups.Product(g.Key.ProductId);
                var unit = lookups.UnitFor(product, 0);
                return new StockRow
                {
                    WarehouseId = g.Key.WarehouseId,
                    WarehouseName = lookups.WarehouseName(g.Key.WarehouseId),
                    ProductId = g.Key.ProductId,
                    Sku = product?.Sku ?? $"#{g.Key.ProductId}",
                    ProductName = product?.Name ?? $"Товар #{g.Key.ProductId}",
                    UnitShortName = unit?.ShortName ?? string.Empty,
                    Quantity = g.Sum(m => m.Quantity),
                    Amount = g.Sum(m => m.Amount)
                };
            })
            .Where(r => r.Quantity != 0m || r.Amount != 0m)
            .OrderBy(r => r.WarehouseName)
            .ThenByDescending(r => r.Amount)
            .ToList();
    }

    public async Task<List<LotRow>> GetLotsAsync(
        int? warehouseId = null, int? productId = null, bool onlyAvailable = false,
        CancellationToken ct = default)
    {
        await using var uow = _uowFactory.Create();
        var lookups = await LoadLookupsAsync(uow, ct);
        var balances = await uow.Lots.GetBalancesAsync(warehouseId, productId, null, ct);
        var sourceMaps = await LoadLotSourceMapsAsync(uow, ct);

        return balances
            .Where(b => !onlyAvailable || b.Quantity > 0m)
            .Select(b => BuildLotRow(b, lookups, sourceMaps))
            .OrderBy(r => r.WarehouseName)
            .ThenBy(r => r.ProductName)
            .ThenBy(r => r.DocDate)
            .ThenBy(r => r.LotId)
            .ToList();
    }

    public async Task<LotDetails?> GetLotDetailsAsync(int lotId, CancellationToken ct = default)
    {
        await using var uow = _uowFactory.Create();
        var lookups = await LoadLookupsAsync(uow, ct);
        var balances = await uow.Lots.GetBalancesAsync(lotId: lotId, ct: ct);
        var balance = balances.FirstOrDefault(b => b.Lot.Id == lotId);
        if (balance is null)
            return null;

        var sourceMaps = await LoadLotSourceMapsAsync(uow, ct);
        var lotRow = BuildLotRow(balance, lookups, sourceMaps);

        var directMovements = await uow.Movements.ListAsync(
            new StockMovementFilter(LotId: lotId), ct);
        var consumptions = await uow.LotConsumptions.ListByLotAsync(lotId, ct);
        var consumptionMovementIds = consumptions.Select(c => c.MovementId).Distinct().ToList();
        var consumptionMovements = (await uow.Movements.ListByIdsAsync(consumptionMovementIds, ct))
            .ToDictionary(m => m.Id);

        var allMovements = directMovements
            .Concat(consumptionMovements.Values)
            .GroupBy(m => m.Id)
            .Select(g => g.First())
            .ToList();
        var numbers = await LoadDocumentNumbersAsync(uow, allMovements.Select(m => m.DocType), ct);

        var temp = new List<(DateOnly Date, int MovementId, int SubId, LotEventRow Row)>();

        foreach (var m in directMovements)
        {
            var operation = m.DocType switch
            {
                DocumentType.Receipt => "Приход (создание партии)",
                DocumentType.Capitalization => m.IsReversal ? "Сторно оприходования" : "Оприходование / возврат в партию",
                _ => m.DocType.ToTitle() + (m.IsReversal ? " · сторно" : string.Empty)
            };

            temp.Add((m.DocDate, m.Id, 0, new LotEventRow
            {
                DocDate = m.DocDate,
                DocType = m.DocType,
                DocumentId = m.DocumentId,
                DocumentNumber = numbers.GetValueOrDefault((m.DocType, m.DocumentId)),
                Operation = operation,
                QuantityEffect = m.Quantity,
                AmountEffect = m.Amount,
                Note = m.IsReversal ? $"Сторно движения #{m.ReversalOfMovementId}" : "Прямое движение по партии"
            }));
        }

        foreach (var c in consumptions)
        {
            if (!consumptionMovements.TryGetValue(c.MovementId, out var m))
                continue;

            var effectSign = m.IsReversal ? 1m : -1m;
            var operation = m.IsReversal
                ? $"Сторно: {m.DocType.ToTitle()}"
                : $"{m.DocType.ToTitle()} (списание по партии)";

            temp.Add((m.DocDate, m.Id, c.Id, new LotEventRow
            {
                DocDate = m.DocDate,
                DocType = m.DocType,
                DocumentId = m.DocumentId,
                DocumentNumber = numbers.GetValueOrDefault((m.DocType, m.DocumentId)),
                Operation = operation,
                QuantityEffect = effectSign * c.Quantity,
                AmountEffect = effectSign * c.Amount,
                Note = $"Списано по цене {c.UnitCost.ToString("0.##", Ru)} ₽ за ед."
            }));
        }

        var events = temp
            .OrderBy(x => x.Date)
            .ThenBy(x => x.MovementId)
            .ThenBy(x => x.SubId)
            .Select(x => x.Row)
            .ToList();

        return new LotDetails
        {
            Lot = lotRow,
            DirectQuantity = balance.DirectQuantity,
            DirectAmount = balance.DirectAmount,
            NetConsumedQuantity = balance.NetConsumedQuantity,
            NetConsumedAmount = balance.NetConsumedAmount,
            Events = events
        };
    }

    public async Task<List<MovementListItem>> GetMovementsAsync(
        DateOnly? from, DateOnly? to, int? warehouseId, DocumentType? docType,
        CancellationToken ct = default)
    {
        await using var uow = _uowFactory.Create();
        var lookups = await LoadLookupsAsync(uow, ct);
        var movements = await uow.Movements.ListAsync(
            new StockMovementFilter(From: from, To: to, WarehouseId: warehouseId, DocType: docType), ct);
        var numbers = await LoadDocumentNumbersAsync(uow, movements.Select(m => m.DocType), ct);

        return movements
            .OrderBy(m => m.DocDate).ThenBy(m => m.Id)
            .Select(m =>
            {
                var product = lookups.Product(m.ProductId);
                var unit = lookups.UnitFor(product, 0);
                return new MovementListItem
                {
                    Id = m.Id,
                    DocType = m.DocType,
                    DocumentId = m.DocumentId,
                    DocumentNumber = numbers.GetValueOrDefault((m.DocType, m.DocumentId)),
                    DocDate = m.DocDate,
                    WarehouseName = lookups.WarehouseName(m.WarehouseId),
                    Sku = product?.Sku ?? string.Empty,
                    ProductName = product?.Name ?? $"Товар #{m.ProductId}",
                    UnitShortName = unit?.ShortName ?? string.Empty,
                    LotId = m.LotId,
                    Quantity = m.Quantity,
                    Amount = m.Amount,
                    CreatedAt = m.CreatedAt,
                    IsReversal = m.IsReversal
                };
            })
            .ToList();
    }

    // ---------------------------------------------------------------- Помощники

    private static async Task<Lookups> LoadLookupsAsync(IWmsUnitOfWork uow, CancellationToken ct)
    {
        return new Lookups
        {
            Warehouses = (await uow.Warehouses.GetAllAsync(ct)).ToDictionary(w => w.Id),
            Products = (await uow.Products.GetAllAsync(ct)).ToDictionary(p => p.Id),
            Units = (await uow.Units.GetAllAsync(ct)).ToDictionary(u => u.Id)
        };
    }

    private static async Task<Dictionary<(DocumentType, int), string>> LoadDocumentNumbersAsync(
        IWmsUnitOfWork uow, IEnumerable<DocumentType> types, CancellationToken ct)
    {
        var result = new Dictionary<(DocumentType, int), string>();
        foreach (var type in types.Distinct())
        {
            switch (type)
            {
                case DocumentType.Receipt:
                    foreach (var d in await uow.Receipts.GetAllAsync(ct))
                        result[(type, d.Id)] = d.Number;
                    break;
                case DocumentType.Sale:
                    foreach (var d in await uow.Sales.GetAllAsync(ct))
                        result[(type, d.Id)] = d.Number;
                    break;
                case DocumentType.Issue:
                    foreach (var d in await uow.Issues.GetAllAsync(ct))
                        result[(type, d.Id)] = d.Number;
                    break;
                case DocumentType.Capitalization:
                    foreach (var d in await uow.Capitalizations.GetAllAsync(ct))
                        result[(type, d.Id)] = d.Number;
                    break;
                case DocumentType.WriteOff:
                    foreach (var d in await uow.WriteOffs.GetAllAsync(ct))
                        result[(type, d.Id)] = d.Number;
                    break;
            }
        }

        return result;
    }

    private sealed class LotSourceMaps
    {
        public Dictionary<int, (int DocId, string Number)> ReceiptByLine { get; } = new();
        public Dictionary<int, (int DocId, string Number)> CapitalizationByLine { get; } = new();
    }

    private static async Task<LotSourceMaps> LoadLotSourceMapsAsync(IWmsUnitOfWork uow, CancellationToken ct)
    {
        var maps = new LotSourceMaps();
        foreach (var r in await uow.Receipts.GetAllAsync(ct))
        {
            foreach (var l in r.Lines)
                maps.ReceiptByLine[l.Id] = (r.Id, r.Number);
        }

        foreach (var c in await uow.Capitalizations.GetAllAsync(ct))
        {
            foreach (var l in c.Lines)
                maps.CapitalizationByLine[l.Id] = (c.Id, c.Number);
        }

        return maps;
    }

    private static LotRow BuildLotRow(LotBalance balance, Lookups lookups, LotSourceMaps sources)
    {
        var lot = balance.Lot;
        var product = lookups.Product(lot.ProductId);
        var unit = lookups.UnitFor(product, 0);
        var row = new LotRow
        {
            LotId = lot.Id,
            WarehouseId = lot.WarehouseId,
            WarehouseName = lookups.WarehouseName(lot.WarehouseId),
            ProductId = lot.ProductId,
            Sku = product?.Sku ?? $"#{lot.ProductId}",
            ProductName = product?.Name ?? $"Товар #{lot.ProductId}",
            UnitShortName = unit?.ShortName ?? string.Empty,
            DocDate = lot.DocDate,
            UnitCost = lot.UnitCost,
            InitialQuantity = lot.InitialQuantity,
            Quantity = balance.Quantity,
            Amount = balance.Amount
        };

        if (lot.ReceiptLineId is int receiptLineId && sources.ReceiptByLine.TryGetValue(receiptLineId, out var receipt))
        {
            row.SourceDocType = DocumentType.Receipt;
            row.SourceDocId = receipt.DocId;
            row.SourceDocNumber = receipt.Number;
        }
        else if (lot.CapitalizationLineId is int capLineId &&
                 sources.CapitalizationByLine.TryGetValue(capLineId, out var cap))
        {
            row.SourceDocType = DocumentType.Capitalization;
            row.SourceDocId = cap.DocId;
            row.SourceDocNumber = cap.Number;
        }

        return row;
    }
}
