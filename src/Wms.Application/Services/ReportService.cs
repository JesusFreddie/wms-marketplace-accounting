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
    private readonly IProductSearchService _productSearch;

    public ReportService(IWmsUnitOfWorkFactory uowFactory, IProductSearchService? productSearch = null)
    {
        _uowFactory = uowFactory;
        _productSearch = productSearch ?? new ProductSearchService(uowFactory);
    }

    private sealed class Lookups
    {
        public Dictionary<int, Warehouse> Warehouses { get; init; } = new();
        public Dictionary<int, Product> Products { get; init; } = new();
        public Dictionary<int, Unit> Units { get; init; } = new();

        /// <summary>Сквозные номера партий по возрастанию даты документа (не внутренние Id).</summary>
        public Dictionary<int, int> LotNumbers { get; init; } = new();

        public string WarehouseName(int id) =>
            Warehouses.TryGetValue(id, out var w) ? w.Name : $"Склад #{id}";

        public Product? Product(int id) => Products.GetValueOrDefault(id);

        public int LotNumber(int lotId) =>
            LotNumbers.TryGetValue(lotId, out var number) ? number : lotId;

        public Unit? UnitFor(Product? product, int fallbackUnitId)
        {
            var unitId = product?.UnitId ?? fallbackUnitId;
            return Units.GetValueOrDefault(unitId);
        }
    }

    // ---------------------------------------------------------------- Дашборд

    public Task<DashboardData> GetDashboardAsync(
        DateOnly from, DateOnly to, int? warehouseId, CancellationToken ct = default) =>
        GetDashboardAsync(from, to, warehouseId, null, ct);

    public async Task<DashboardData> GetDashboardAsync(
        DateOnly from, DateOnly to, int? warehouseId,
        IReadOnlyCollection<Marketplace?>? marketplaces, CancellationToken ct = default)
    {
        if (from > to)
            (from, to) = (to, from);
        var mpFilter = NormalizeMarketplaces(marketplaces);

        await using var uow = _uowFactory.Create();
        var lookups = await LoadLookupsAsync(uow, ct);

        var warehouseLabel = warehouseId is int wid
            ? lookups.WarehouseName(wid)
            : "Все склады";

        var sales = await uow.Sales.GetAllAsync(ct);
        var movementsTo = await uow.Movements.ListAsync(
            new StockMovementFilter(To: to, WarehouseId: warehouseId), ct);
        var periodMovements = movementsTo.Where(m => m.DocDate >= from).ToList();

        var ctx = await BuildProfitContextAsync(uow, from, to, warehouseId, mpFilter, sales, periodMovements, ct);

        var revenue = ctx.RevenueLines.Sum(x => x.Line.Amount);
        var cogs = ctx.SaleMovements.Sum(m => -m.Amount);
        var grossProfit = revenue - cogs;
        var margin = revenue == 0m ? 0m : grossProfit / revenue * 100m;

        var variable = ctx.Expenses.Where(e => e.Kind?.IsVariable == true).Sum(e => e.Amount);
        var indirect = ctx.Expenses.Where(e => e.Kind?.IsVariable != true).Sum(e => e.Amount);
        var contribution = grossProfit - variable;
        var net = contribution - indirect;

        var breakdown = BuildMarketplaceBreakdown(ctx);

        var data = new DashboardData
        {
            From = from,
            To = to,
            WarehouseId = warehouseId,
            WarehouseLabel = warehouseLabel,
            Marketplaces = mpFilter?.ToList() ?? new List<Marketplace?>(),
            Revenue = revenue,
            Cogs = cogs,
            GrossProfit = grossProfit,
            MarginPercent = margin,
            GrossMarginPercent = revenue == 0m ? null : grossProfit / revenue * 100m,
            VariableExpenses = variable,
            ContributionProfit = contribution,
            ContributionMarginPercent = revenue == 0m ? null : contribution / revenue * 100m,
            IndirectExpenses = indirect,
            NetProfit = net,
            NetMarginPercent = revenue == 0m ? null : net / revenue * 100m,
            UnallocatedIndirectExpenses = ctx.Expenses
                .Where(e => e.Kind?.IsVariable != true && e.Marketplace is null)
                .Sum(e => e.Amount),
            MarketplaceBreakdown = breakdown.Rows,
            WriteOffCost = -periodMovements.Where(m => m.DocType == DocumentType.WriteOff).Sum(m => m.Amount),
            IssueCost = -periodMovements.Where(m => m.DocType == DocumentType.Issue).Sum(m => m.Amount),
            CapitalizationAmount = periodMovements.Where(m => m.DocType == DocumentType.Capitalization).Sum(m => m.Amount),
            ReceiptAmount = periodMovements.Where(m => m.DocType == DocumentType.Receipt).Sum(m => m.Amount),
            InventoryQuantity = movementsTo.Sum(m => m.Quantity),
            InventoryValue = movementsTo.Sum(m => m.Amount),
            InventoryQuantityByUnit = GroupQuantities(movementsTo.Select(m =>
            {
                var product = lookups.Product(m.ProductId);
                var unit = lookups.UnitFor(product, 0);
                return new QuantityByUnit
                {
                    UnitId = unit?.Id ?? 0,
                    OkeiCode = unit?.OkeiCode ?? string.Empty,
                    ShortName = unit?.ShortName ?? string.Empty,
                    Quantity = m.Quantity
                };
            }))
        };

        // Динамика по дням / неделям / месяцам.
        var buckets = BuildBuckets(from, to, out var granularity);
        data.ChartTitle = "Выручка, себестоимость и валовая прибыль";
        data.ChartSubtitle = $"{granularity} · {from.ToString("dd.MM.yyyy", Ru)} — {to.ToString("dd.MM.yyyy", Ru)}";

        foreach (var bucket in buckets)
        {
            var bucketRevenue = ctx.RevenueLines
                .Where(x => x.Sale.DocDate >= bucket.From && x.Sale.DocDate <= bucket.To)
                .Sum(x => x.Line.Amount);
            var bucketCogs = -ctx.SaleMovements
                .Where(m => m.DocDate >= bucket.From && m.DocDate <= bucket.To)
                .Sum(m => m.Amount);
            var bucketVariable = ctx.Expenses
                .Where(e => e.Kind?.IsVariable == true && e.ExpenseDate >= bucket.From && e.ExpenseDate <= bucket.To)
                .Sum(e => e.Amount);
            var bucketIndirect = ctx.Expenses
                .Where(e => e.Kind?.IsVariable != true && e.ExpenseDate >= bucket.From && e.ExpenseDate <= bucket.To)
                .Sum(e => e.Amount);
            var bucketGross = bucketRevenue - bucketCogs;
            var bucketContribution = bucketGross - bucketVariable;

            data.Chart.Add(new ChartPoint
            {
                From = bucket.From,
                To = bucket.To,
                Label = bucket.Label,
                FullLabel = bucket.FullLabel,
                Revenue = bucketRevenue,
                Cogs = bucketCogs,
                GrossProfit = bucketGross,
                ContributionProfit = bucketContribution,
                NetProfit = bucketContribution - bucketIndirect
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
                Amount = g.Sum(m => m.Amount),
                QuantityByUnit = GroupQuantities(g.Select(m =>
                {
                    var product = lookups.Product(m.ProductId);
                    var unit = lookups.UnitFor(product, 0);
                    return new QuantityByUnit
                    {
                        UnitId = unit?.Id ?? 0,
                        OkeiCode = unit?.OkeiCode ?? string.Empty,
                        ShortName = unit?.ShortName ?? string.Empty,
                        Quantity = m.Quantity
                    };
                }))
            })
            .Where(x => x.Amount != 0m || x.Quantity != 0m)
            .OrderByDescending(x => x.Amount)
            .ToList();

        return data;
    }

    public async Task<MarketplaceBreakdown> GetMarketplaceBreakdownAsync(
        DateOnly from, DateOnly to, int? warehouseId = null,
        IReadOnlyCollection<Marketplace?>? marketplaces = null, CancellationToken ct = default)
    {
        if (from > to)
            (from, to) = (to, from);
        var mpFilter = NormalizeMarketplaces(marketplaces);

        await using var uow = _uowFactory.Create();
        var sales = await uow.Sales.GetAllAsync(ct);
        var movements = await uow.Movements.ListAsync(
            new StockMovementFilter(From: from, To: to, WarehouseId: warehouseId), ct);
        var ctx = await BuildProfitContextAsync(uow, from, to, warehouseId, mpFilter, sales, movements, ct);
        return BuildMarketplaceBreakdown(ctx);
    }

    private static List<Marketplace?>? NormalizeMarketplaces(IReadOnlyCollection<Marketplace?>? marketplaces) =>
        marketplaces is null || marketplaces.Count == 0 ? null : marketplaces.Distinct().ToList();

    private static bool MarketplaceAllowed(List<Marketplace?>? filter, Marketplace? value) =>
        filter is null || filter.Contains(value);

    private sealed record SaleLineInfo(Sale Sale, SaleLine Line, Marketplace? Marketplace);

    private sealed class ProfitContext
    {
        public List<SaleLineInfo> RevenueLines { get; init; } = new();
        public List<StockMovement> SaleMovements { get; init; } = new();
        public List<ExpenseEntry> Expenses { get; init; } = new();
        public Dictionary<(int SaleId, int LineId), (Marketplace? Marketplace, int ProductId)> AllSaleLines { get; init; } = new();
    }

    private static async Task<ProfitContext> BuildProfitContextAsync(
        IWmsUnitOfWork uow,
        DateOnly from,
        DateOnly to,
        int? warehouseId,
        List<Marketplace?>? marketplaces,
        List<Sale> sales,
        List<StockMovement> periodMovements,
        CancellationToken ct)
    {
        var allSaleLines = new Dictionary<(int SaleId, int LineId), (Marketplace? Marketplace, int ProductId)>();
        foreach (var sale in sales)
        {
            foreach (var line in sale.Lines)
                allSaleLines[(sale.Id, line.Id)] = (line.Marketplace ?? sale.Marketplace, line.ProductId);
        }

        var revenueLines = new List<SaleLineInfo>();
        foreach (var sale in sales)
        {
            if (sale.Status != DocumentStatus.Posted ||
                sale.ReversedAt is not null ||
                sale.DocDate < from || sale.DocDate > to ||
                (warehouseId is int wid && sale.WarehouseId != wid))
                continue;

            foreach (var line in sale.Lines)
            {
                var mp = line.Marketplace ?? sale.Marketplace;
                if (!MarketplaceAllowed(marketplaces, mp))
                    continue;
                revenueLines.Add(new SaleLineInfo(sale, line, mp));
            }
        }

        var saleMovements = new List<StockMovement>();
        foreach (var m in periodMovements.Where(m => m.DocType == DocumentType.Sale && m.DocDate >= from && m.DocDate <= to))
        {
            if (marketplaces is not null)
            {
                var mp = allSaleLines.TryGetValue((m.DocumentId, m.DocLineId), out var info) ? info.Marketplace : null;
                if (!MarketplaceAllowed(marketplaces, mp))
                    continue;
            }
            saleMovements.Add(m);
        }

        var expenses = new List<ExpenseEntry>();
        foreach (var e in await uow.Expenses.GetAllAsync(ct))
        {
            if (e.Status != ExpenseStatus.Posted || e.Kind is null)
                continue;
            if (e.ExpenseDate < from || e.ExpenseDate > to)
                continue;
            if (warehouseId is int filtWid && e.WarehouseId is int entryWid && entryWid != filtWid)
                continue;
            if (!MarketplaceAllowed(marketplaces, e.Marketplace))
                continue;
            expenses.Add(e);
        }

        return new ProfitContext
        {
            RevenueLines = revenueLines,
            SaleMovements = saleMovements,
            Expenses = expenses,
            AllSaleLines = allSaleLines
        };
    }

    private static MarketplaceBreakdown BuildMarketplaceBreakdown(ProfitContext ctx)
    {
        var marketplaces = new Marketplace?[]
        {
            Marketplace.Ozon, Marketplace.Wildberries, Marketplace.Other, null
        };

        decimal RevenueFor(Marketplace? mp) =>
            ctx.RevenueLines.Where(x => x.Marketplace == mp).Sum(x => x.Line.Amount);

        decimal CogsFor(Marketplace? mp)
        {
            decimal total = 0m;
            foreach (var m in ctx.SaleMovements)
            {
                var lineMp = ctx.AllSaleLines.TryGetValue((m.DocumentId, m.DocLineId), out var info)
                    ? info.Marketplace
                    : null;
                if (lineMp == mp)
                    total += -m.Amount;
            }
            return total;
        }

        decimal ExpenseFor(Marketplace? mp, bool variable) =>
            ctx.Expenses.Where(e => e.Marketplace == mp && (e.Kind?.IsVariable == true) == variable)
                .Sum(e => e.Amount);

        var rows = new List<MarketplaceBreakdownRow>();
        foreach (var mp in marketplaces)
        {
            var revenue = RevenueFor(mp);
            var cogs = CogsFor(mp);
            var gross = revenue - cogs;
            var variable = ExpenseFor(mp, true);
            var contribution = gross - variable;
            var indirect = ExpenseFor(mp, false);
            var net = contribution - indirect;
            rows.Add(new MarketplaceBreakdownRow
            {
                Marketplace = mp,
                Label = mp is Marketplace m ? m.ToTitle() : "Вне площадок",
                Revenue = revenue,
                Cogs = cogs,
                GrossProfit = gross,
                GrossMarginPercent = revenue == 0m ? null : gross / revenue * 100m,
                VariableExpenses = variable,
                ContributionProfit = contribution,
                ContributionMarginPercent = revenue == 0m ? null : contribution / revenue * 100m,
                IndirectExpenses = indirect,
                UnallocatedIndirectExpenses = mp is null ? indirect : 0m,
                NetProfit = net,
                NetMarginPercent = revenue == 0m ? null : net / revenue * 100m
            });
        }

        var total = new MarketplaceBreakdownRow
        {
            Marketplace = null,
            Label = "Итого",
            Revenue = rows.Sum(r => r.Revenue),
            Cogs = rows.Sum(r => r.Cogs),
            GrossProfit = rows.Sum(r => r.GrossProfit),
            VariableExpenses = rows.Sum(r => r.VariableExpenses),
            ContributionProfit = rows.Sum(r => r.ContributionProfit),
            IndirectExpenses = rows.Sum(r => r.IndirectExpenses),
            UnallocatedIndirectExpenses = rows.Sum(r => r.UnallocatedIndirectExpenses),
            NetProfit = rows.Sum(r => r.NetProfit)
        };
        total.GrossMarginPercent = total.Revenue == 0m ? null : total.GrossProfit / total.Revenue * 100m;
        total.ContributionMarginPercent = total.Revenue == 0m ? null : total.ContributionProfit / total.Revenue * 100m;
        total.NetMarginPercent = total.Revenue == 0m ? null : total.NetProfit / total.Revenue * 100m;

        return new MarketplaceBreakdown { Rows = rows, Total = total };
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

    public Task<DrilldownResult> GetDrilldownAsync(
        string metric, DateOnly from, DateOnly to, int? warehouseId, CancellationToken ct = default) =>
        GetDrilldownAsync(metric, from, to, warehouseId, null, ct);

    public async Task<DrilldownResult> GetDrilldownAsync(
        string metric, DateOnly from, DateOnly to, int? warehouseId,
        IReadOnlyCollection<Marketplace?>? marketplaces, CancellationToken ct = default)
    {
        if (from > to)
            (from, to) = (to, from);
        var mpFilter = NormalizeMarketplaces(marketplaces);

        return metric switch
        {
            DrilldownMetrics.Revenue => await GetSalesDrilldownAsync(
                DrilldownMetrics.Revenue, from, to, warehouseId, mpFilter, ct),
            DrilldownMetrics.GrossProfit => await GetSalesDrilldownAsync(
                DrilldownMetrics.GrossProfit, from, to, warehouseId, mpFilter, ct),
            DrilldownMetrics.Margin => await GetSalesDrilldownAsync(
                DrilldownMetrics.Margin, from, to, warehouseId, mpFilter, ct),
            DrilldownMetrics.Cogs => await GetCogsDrilldownAsync(from, to, warehouseId, mpFilter, ct),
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
            DrilldownMetrics.VariableExpenses => await GetExpenseDrilldownAsync(
                DrilldownMetrics.VariableExpenses, from, to, warehouseId, mpFilter, true, ct),
            DrilldownMetrics.IndirectExpenses => await GetExpenseDrilldownAsync(
                DrilldownMetrics.IndirectExpenses, from, to, warehouseId, mpFilter, false, ct),
            DrilldownMetrics.ContributionProfit => await GetProfitDrilldownAsync(
                DrilldownMetrics.ContributionProfit, from, to, warehouseId, mpFilter, ct),
            DrilldownMetrics.NetProfit => await GetProfitDrilldownAsync(
                DrilldownMetrics.NetProfit, from, to, warehouseId, mpFilter, ct),
            _ => throw new DomainException("Неизвестный показатель дашборда.")
        };
    }

    private async Task<DrilldownResult> GetSalesDrilldownAsync(
        string metric, DateOnly from, DateOnly to, int? warehouseId,
        List<Marketplace?>? marketplaces, CancellationToken ct)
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
                var lineMarketplace = line.Marketplace ?? sale.Marketplace;
                if (!MarketplaceAllowed(marketplaces, lineMarketplace))
                    continue;

                var product = lookups.Product(line.ProductId);
                var unit = lookups.UnitFor(product, line.UnitId);
                var revenue = line.Amount;
                var cost = costByLine is null ? 0m : costByLine.GetValueOrDefault((sale.Id, line.Id), 0m);
                var profit = revenue - cost;
                var margin = revenue == 0m ? 0m : profit / revenue * 100m;

                totalRevenue += revenue;
                totalCost += cost;

                var note = line.ExternalOrderId is not null
                    ? $"{lineMarketplace?.ToTitle()} №{line.ExternalOrderId}"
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
                    UnitId = unit?.Id ?? 0,
                    UnitOkeiCode = unit?.OkeiCode ?? string.Empty,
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
        result.TotalMarginPercent = totalRevenue == 0m
            ? null
            : (totalRevenue - totalCost) / totalRevenue * 100m;
        result.QuantityByUnit = GroupQuantities(result.Rows.Select(r => new QuantityByUnit
        {
            UnitId = r.UnitId,
            OkeiCode = r.UnitOkeiCode,
            ShortName = r.UnitShortName,
            Quantity = r.Quantity
        }));

        return result;
    }

    private async Task<DrilldownResult> GetCogsDrilldownAsync(
        DateOnly from, DateOnly to, int? warehouseId,
        List<Marketplace?>? marketplaces, CancellationToken ct)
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
        var lineMarketplaces = activeSales
            .SelectMany(s => s.Lines.Select(l => (Key: (s.Id, l.Id), Mp: (Marketplace?)(l.Marketplace ?? s.Marketplace))))
            .ToDictionary(x => x.Key, x => x.Mp);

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
                     .Where(m => marketplaces is null ||
                                 MarketplaceAllowed(marketplaces,
                                     lineMarketplaces.GetValueOrDefault((m.DocumentId, m.DocLineId))))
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
                    UnitId = unit?.Id ?? 0,
                    UnitOkeiCode = unit?.OkeiCode ?? string.Empty,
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
                    UnitId = unit?.Id ?? 0,
                    UnitOkeiCode = unit?.OkeiCode ?? string.Empty,
                    UnitShortName = unit?.ShortName ?? string.Empty,
                    Operation = "Списание по FIFO",
                    Quantity = c.Quantity,
                    Amount = c.Amount,
                    Note = $"Партия №{lookups.LotNumber(c.LotId)} · цена {c.UnitCost.ToString("0.##", Ru)} ₽",
                    LotId = c.LotId
                });
            }
        }

        result.Total = result.Rows.Sum(r => r.Amount);
        result.QuantityByUnit = GroupQuantities(result.Rows.Select(r => new QuantityByUnit
        {
            UnitId = r.UnitId,
            OkeiCode = r.UnitOkeiCode,
            ShortName = r.UnitShortName,
            Quantity = r.Quantity
        }));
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
                : "Количество запасов в разбивке по единицам измерения (ОКЕИ) на конец выбранной даты (все движения до неё включительно). Каждая строка — движение регистра.",
            TotalNote = isValue ? "₽" : "по единицам"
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
                UnitId = unit?.Id ?? 0,
                UnitOkeiCode = unit?.OkeiCode ?? string.Empty,
                UnitShortName = unit?.ShortName ?? string.Empty,
                Operation = m.DocType.ToTitle() + (m.IsReversal ? " · сторно" : string.Empty),
                Quantity = m.Quantity,
                Amount = m.Amount,
                Note = m.LotId is int lotId ? $"Партия №{lookups.LotNumber(lotId)}" : null,
                LotId = m.LotId
            });
        }

        result.QuantityByUnit = GroupQuantities(result.Rows.Select(r => new QuantityByUnit
        {
            UnitId = r.UnitId,
            OkeiCode = r.UnitOkeiCode,
            ShortName = r.UnitShortName,
            Quantity = r.Quantity
        }));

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
                DocumentType.Receipt => m.LotId is int lotId ? $"Партия №{lookups.LotNumber(lotId)}" : null,
                DocumentType.WriteOff => writeOffs.TryGetValue(m.DocumentId, out var wo)
                    ? $"Причина: {wo.Reason.ToTitle()}"
                    : null,
                DocumentType.Capitalization => BuildCapitalizationNote(m, capLines, lookups),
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
                UnitId = unit?.Id ?? 0,
                UnitOkeiCode = unit?.OkeiCode ?? string.Empty,
                UnitShortName = unit?.ShortName ?? string.Empty,
                Operation = baseOperation + (m.IsReversal ? " · сторно" : string.Empty),
                Quantity = sign * m.Quantity,
                Amount = sign * m.Amount,
                Note = note,
                LotId = m.LotId
            });
        }

        result.Total = result.Rows.Sum(r => r.Amount);
        result.QuantityByUnit = GroupQuantities(result.Rows.Select(r => new QuantityByUnit
        {
            UnitId = r.UnitId,
            OkeiCode = r.UnitOkeiCode,
            ShortName = r.UnitShortName,
            Quantity = r.Quantity
        }));
        return result;
    }

    private async Task<DrilldownResult> GetExpenseDrilldownAsync(
        string metric, DateOnly from, DateOnly to, int? warehouseId,
        List<Marketplace?>? marketplaces, bool variable, CancellationToken ct)
    {
        await using var uow = _uowFactory.Create();
        var lookups = await LoadLookupsAsync(uow, ct);
        var sales = await uow.Sales.GetAllAsync(ct);
        var movements = await uow.Movements.ListAsync(
            new StockMovementFilter(From: from, To: to, WarehouseId: warehouseId), ct);
        var ctx = await BuildProfitContextAsync(uow, from, to, warehouseId, marketplaces, sales, movements, ct);

        var result = new DrilldownResult
        {
            Metric = metric,
            From = from,
            To = to,
            Title = variable ? "Переменные затраты" : "Косвенные затраты",
            Description = variable
                ? "Проведённые записи переменных затрат (комиссия, логистика, эквайринг и др.) за период."
                : "Проведённые записи косвенных затрат (хранение, реклама, штрафы и др.) за период.",
            TotalNote = "₽"
        };

        var filtered = ctx.Expenses
            .Where(e => (e.Kind?.IsVariable == true) == variable)
            .OrderBy(e => e.ExpenseDate).ThenBy(e => e.Id);

        foreach (var e in filtered)
        {
            AddExpenseRow(result, e, lookups, null, 1m);
        }

        result.Total = result.Rows.Sum(r => r.Amount);
        return result;
    }

    private async Task<DrilldownResult> GetProfitDrilldownAsync(
        string metric, DateOnly from, DateOnly to, int? warehouseId,
        List<Marketplace?>? marketplaces, CancellationToken ct)
    {
        await using var uow = _uowFactory.Create();
        var lookups = await LoadLookupsAsync(uow, ct);
        var sales = await uow.Sales.GetAllAsync(ct);
        var movements = await uow.Movements.ListAsync(
            new StockMovementFilter(From: from, To: to, WarehouseId: warehouseId), ct);
        var ctx = await BuildProfitContextAsync(uow, from, to, warehouseId, marketplaces, sales, movements, ct);

        var isNet = metric == DrilldownMetrics.NetProfit;
        var result = new DrilldownResult
        {
            Metric = metric,
            From = from,
            To = to,
            Title = isNet ? "Чистая прибыль" : "Маржинальная прибыль",
            Description = isNet
                ? "Маржинальная прибыль (валовая прибыль минус переменные затраты) минус косвенные затраты. Строки — продажи и записи затрат."
                : "Валовая прибыль минус переменные затраты. Строки — продажи и записи переменных затрат.",
            TotalNote = "₽"
        };

        var costByLine = ctx.SaleMovements
            .Where(m => !m.IsReversal)
            .GroupBy(m => (m.DocumentId, m.DocLineId))
            .ToDictionary(g => g.Key, g => -g.Sum(m => m.Amount));

        foreach (var info in ctx.RevenueLines
                     .OrderBy(x => x.Sale.DocDate).ThenBy(x => x.Sale.Id).ThenBy(x => x.Line.Id))
        {
            var line = info.Line;
            var sale = info.Sale;
            var product = lookups.Product(line.ProductId);
            var unit = lookups.UnitFor(product, line.UnitId);
            var cost = costByLine.GetValueOrDefault((sale.Id, line.Id), 0m);
            var gross = line.Amount - cost;

            result.Rows.Add(new DrilldownRow
            {
                DocDate = sale.DocDate,
                DocType = DocumentType.Sale,
                DocumentId = sale.Id,
                DocumentNumber = sale.Number,
                WarehouseName = lookups.WarehouseName(sale.WarehouseId),
                ProductName = product?.Name ?? $"Товар #{line.ProductId}",
                Sku = product?.Sku ?? string.Empty,
                UnitId = unit?.Id ?? 0,
                UnitOkeiCode = unit?.OkeiCode ?? string.Empty,
                UnitShortName = unit?.ShortName ?? string.Empty,
                Operation = "Продажа · валовая прибыль",
                Quantity = line.Quantity,
                Amount = gross,
                Note = line.ExternalOrderId is not null
                    ? $"{info.Marketplace?.ToTitle()} №{line.ExternalOrderId}"
                    : null
            });
        }

        var expenses = ctx.Expenses
            .Where(e => isNet || e.Kind?.IsVariable == true)
            .OrderBy(e => e.ExpenseDate).ThenBy(e => e.Id);
        foreach (var e in expenses)
        {
            AddExpenseRow(result, e, lookups, "Затрата", -1m);
        }

        result.Total = result.Rows.Sum(r => r.Amount);
        var revenue = ctx.RevenueLines.Sum(x => x.Line.Amount);
        result.TotalMarginPercent = revenue == 0m ? null : result.Total / revenue * 100m;
        result.QuantityByUnit = GroupQuantities(result.Rows
            .Where(r => r.UnitShortName.Length > 0)
            .Select(r => new QuantityByUnit
            {
                UnitId = r.UnitId,
                OkeiCode = r.UnitOkeiCode,
                ShortName = r.UnitShortName,
                Quantity = r.Quantity
            }));
        return result;
    }

    private static void AddExpenseRow(
        DrilldownResult result, ExpenseEntry e, Lookups lookups, string? defaultOperation, decimal sign)
    {
        var product = e.ProductId is int pid ? lookups.Product(pid) : null;
        var notes = new List<string>();
        if (!string.IsNullOrWhiteSpace(e.DocumentNumber))
            notes.Add($"док. {e.DocumentNumber}");
        if (e.SaleId is int saleId)
            notes.Add($"продажа #{saleId}");
        if (!string.IsNullOrWhiteSpace(e.Comment))
            notes.Add(e.Comment!);

        result.Rows.Add(new DrilldownRow
        {
            DocDate = e.ExpenseDate,
            DocType = null,
            DocumentId = null,
            DocumentNumber = e.DocumentNumber,
            WarehouseName = e.WarehouseId is int wid
                ? lookups.WarehouseName(wid)
                : e.Marketplace is Marketplace mp ? mp.ToTitle() : "Без склада",
            ProductName = product?.Name ?? (e.SaleId is int sid ? $"Продажа #{sid}" : "Общие затраты"),
            Sku = product?.Sku ?? string.Empty,
            Operation = (defaultOperation is null ? string.Empty : defaultOperation + ": ") +
                        (e.Kind?.Name ?? $"Вид #{e.ExpenseKindId}") +
                        (e.IsReversal ? " · сторно" : string.Empty),
            Quantity = 0m,
            Amount = sign * e.Amount,
            Note = notes.Count == 0 ? null : string.Join(" · ", notes),
            ExpenseEntryId = e.Id
        });
    }

    private static string? BuildCapitalizationNote(
        StockMovement m, IReadOnlyDictionary<int, CapitalizationLine> capLines, Lookups lookups)
    {
        if (!capLines.TryGetValue(m.DocLineId, out var line))
            return m.LotId is int id ? $"Партия №{lookups.LotNumber(id)}" : null;

        var kind = line.ReturnToOriginalLot ? "Возврат в партию" : "Новая партия";
        return m.LotId is int lotId ? $"{kind} №{lookups.LotNumber(lotId)}" : kind;
    }

    public Task<List<TopProductRow>> GetTopProductsAsync(
        DateOnly from, DateOnly to, int? warehouseId, int limit, CancellationToken ct = default) =>
        GetTopProductsAsync(from, to, warehouseId, limit, false, null, ct);

    public async Task<List<TopProductRow>> GetTopProductsAsync(
        DateOnly from, DateOnly to, int? warehouseId, int limit, bool sortByProfit,
        IReadOnlyCollection<Marketplace?>? marketplaces = null, CancellationToken ct = default)
    {
        if (from > to)
            (from, to) = (to, from);
        var mpFilter = NormalizeMarketplaces(marketplaces);

        await using var uow = _uowFactory.Create();
        var lookups = await LoadLookupsAsync(uow, ct);
        var sales = await uow.Sales.GetAllAsync(ct);

        var activeSales = sales
            .Where(s => s.Status == DocumentStatus.Posted &&
                        s.ReversedAt is null &&
                        s.DocDate >= from && s.DocDate <= to &&
                        (warehouseId is null || s.WarehouseId == warehouseId))
            .ToList();
        var activeIds = activeSales.Select(s => s.Id).ToHashSet();
        var lineInfo = activeSales
            .SelectMany(s => s.Lines.Select(l => new
            {
                SaleId = s.Id,
                LineId = l.Id,
                l.ProductId,
                l.Quantity,
                l.Amount,
                Marketplace = (Marketplace?)(l.Marketplace ?? s.Marketplace)
            }))
            .Where(x => MarketplaceAllowed(mpFilter, x.Marketplace))
            .ToList();
        var lineProduct = lineInfo.ToDictionary(x => (x.SaleId, x.LineId), x => x.ProductId);

        var movements = await uow.Movements.ListAsync(
            new StockMovementFilter(From: from, To: to, WarehouseId: warehouseId, DocType: DocumentType.Sale), ct);

        var costByProduct = new Dictionary<int, decimal>();
        foreach (var m in movements.Where(m => !m.IsReversal && activeIds.Contains(m.DocumentId)))
        {
            if (mpFilter is not null)
            {
                var allowed = lineInfo.Any(x => x.SaleId == m.DocumentId && x.LineId == m.DocLineId);
                if (!allowed) continue;
            }
            var productId = lineProduct.TryGetValue((m.DocumentId, m.DocLineId), out var pid) ? pid : m.ProductId;
            costByProduct[productId] = costByProduct.GetValueOrDefault(productId) + -m.Amount;
        }

        var rows = lineInfo
            .GroupBy(x => x.ProductId)
            .Select(g =>
            {
                var product = lookups.Product(g.Key);
                var amount = g.Sum(x => x.Amount);
                var cost = costByProduct.GetValueOrDefault(g.Key);
                return new TopProductRow
                {
                    ProductId = g.Key,
                    Sku = product?.Sku ?? $"#{g.Key}",
                    Name = product?.Name ?? $"Товар #{g.Key}",
                    Quantity = g.Sum(x => x.Quantity),
                    Amount = amount,
                    Cost = cost,
                    Profit = amount - cost,
                    MarginPercent = amount == 0m ? null : (amount - cost) / amount * 100m
                };
            });

        rows = sortByProfit
            ? rows.OrderByDescending(x => x.Profit).ThenByDescending(x => x.Amount)
            : rows.OrderByDescending(x => x.Amount);

        return rows.Take(limit).ToList();
    }

    // ---------------------------------------------------------------- Прибыльность по товарам

    public async Task<ProductProfitabilityResult> GetProductProfitabilityAsync(
        ProductProfitabilityQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var from = query.From;
        var to = query.To;
        if (from > to)
            (from, to) = (to, from);
        var mpFilter = NormalizeMarketplaces(query.Marketplaces);
        var take = query.Take <= 0 ? 50 : Math.Min(query.Take, 200);
        var skip = Math.Max(0, query.Skip);

        // Тот же сервис поиска товаров, что и в пикере: фильтр по тексту и справочные данные.
        var matchingIds = new HashSet<int>();
        var searchSkip = 0;
        while (true)
        {
            var page = await _productSearch.SearchAsync(new ProductSearchQuery
            {
                Text = query.Text,
                IncludeInactive = query.IncludeInactive,
                Sort = ProductSearchSort.Sku,
                Skip = searchSkip,
                Take = ProductSearchService.MaxTake
            }, ct);
            foreach (var item in page.Items)
                matchingIds.Add(item.ProductId);
            if (!page.HasMore || page.Items.Count == 0)
                break;
            searchSkip += page.Items.Count;
        }

        await using var uow = _uowFactory.Create();
        var products = (await uow.Products.GetAllAsync(ct)).ToDictionary(p => p.Id);
        var units = (await uow.Units.GetAllAsync(ct)).ToDictionary(u => u.Id);
        var sales = await uow.Sales.GetAllAsync(ct);

        var allSaleLinesById = new Dictionary<int, (Sale Sale, SaleLine Line)>();
        foreach (var sale in sales)
            foreach (var line in sale.Lines)
                allSaleLinesById[line.Id] = (sale, line);

        var activeSaleIds = new HashSet<int>();
        var revenueByProduct = new Dictionary<int, decimal>();
        var quantityByProduct = new Dictionary<int, decimal>();
        var unitByProduct = new Dictionary<int, int>();
        var lineInfo = new Dictionary<(int SaleId, int LineId), (Marketplace? Marketplace, int ProductId)>();

        foreach (var sale in sales)
        {
            foreach (var line in sale.Lines)
                lineInfo[(sale.Id, line.Id)] = (line.Marketplace ?? sale.Marketplace, line.ProductId);
        }

        foreach (var sale in sales)
        {
            if (sale.Status != DocumentStatus.Posted ||
                sale.ReversedAt is not null ||
                sale.DocDate < from || sale.DocDate > to ||
                (query.WarehouseId is int wid && sale.WarehouseId != wid))
                continue;

            activeSaleIds.Add(sale.Id);
            foreach (var line in sale.Lines)
            {
                var mp = line.Marketplace ?? sale.Marketplace;
                if (!MarketplaceAllowed(mpFilter, mp))
                    continue;

                revenueByProduct[line.ProductId] = revenueByProduct.GetValueOrDefault(line.ProductId) + line.Amount;
                quantityByProduct[line.ProductId] = quantityByProduct.GetValueOrDefault(line.ProductId) + line.Quantity;
                if (!unitByProduct.ContainsKey(line.ProductId))
                {
                    unitByProduct[line.ProductId] = products.TryGetValue(line.ProductId, out var p)
                        ? p.UnitId
                        : line.UnitId;
                }
            }
        }

        var costByProduct = new Dictionary<int, decimal>();
        var movements = await uow.Movements.ListAsync(
            new StockMovementFilter(From: from, To: to, WarehouseId: query.WarehouseId, DocType: DocumentType.Sale), ct);
        foreach (var m in movements.Where(m => !m.IsReversal && activeSaleIds.Contains(m.DocumentId)))
        {
            var info = lineInfo.GetValueOrDefault((m.DocumentId, m.DocLineId));
            if (mpFilter is not null && !MarketplaceAllowed(mpFilter, info.Marketplace))
                continue;
            var pid = info.ProductId != 0 ? info.ProductId : m.ProductId;
            costByProduct[pid] = costByProduct.GetValueOrDefault(pid) + -m.Amount;
        }

        var expenses = new List<ExpenseEntry>();
        foreach (var e in await uow.Expenses.GetAllAsync(ct))
        {
            if (e.Status != ExpenseStatus.Posted || e.Kind is null)
                continue;
            if (e.ExpenseDate < from || e.ExpenseDate > to)
                continue;
            if (query.WarehouseId is int filterWid && e.WarehouseId is int entryWid && entryWid != filterWid)
                continue;
            if (!MarketplaceAllowed(mpFilter, e.Marketplace))
                continue;
            expenses.Add(e);
        }

        var directByProduct = new Dictionary<int, decimal>();
        var linkedExpenseIds = new HashSet<int>();
        var salesById = sales.ToDictionary(s => s.Id);
        foreach (var e in expenses)
        {
            if (e.ProductId is int productId)
            {
                directByProduct[productId] = directByProduct.GetValueOrDefault(productId) + e.Amount;
                linkedExpenseIds.Add(e.Id);
            }
            else if (e.SaleLineId is int saleLineId && allSaleLinesById.TryGetValue(saleLineId, out var lineEntry))
            {
                var pid = lineEntry.Line.ProductId;
                directByProduct[pid] = directByProduct.GetValueOrDefault(pid) + e.Amount;
                linkedExpenseIds.Add(e.Id);
            }
            else if (e.SaleId is int saleId && salesById.TryGetValue(saleId, out var sale) && sale.Lines.Count > 0)
            {
                var shares = AllocateByWeights(e.Amount,
                    sale.Lines.Select(l => (l.ProductId, l.Amount)).ToList());
                foreach (var (pid, amount) in shares)
                    directByProduct[pid] = directByProduct.GetValueOrDefault(pid) + amount;
                linkedExpenseIds.Add(e.Id);
            }
        }

        var indirectTotal = expenses
            .Where(e => e.Kind?.IsVariable == false)
            .Sum(e => e.Amount);
        // Прямые затраты (привязанные к товару/продаже) не распределяем повторно.
        var indirectPoolForAllocation = expenses
            .Where(e => e.Kind?.IsVariable == false && !linkedExpenseIds.Contains(e.Id))
            .Sum(e => e.Amount);
        var unallocatedVariable = expenses
            .Where(e => e.Kind?.IsVariable == true && !linkedExpenseIds.Contains(e.Id))
            .Sum(e => e.Amount);
        var allocatedIndirect = AllocateByWeights(indirectPoolForAllocation,
            revenueByProduct.Where(kv => kv.Value > 0m)
                .Select(kv => (kv.Key, kv.Value)).ToList());
        var unallocatedIndirect = indirectPoolForAllocation - allocatedIndirect.Values.Sum();

        var rows = new List<ProductProfitabilityRow>();
        foreach (var product in products.Values)
        {
            var pid = product.Id;
            var revenue = revenueByProduct.GetValueOrDefault(pid);
            var cost = costByProduct.GetValueOrDefault(pid);
            var qty = quantityByProduct.GetValueOrDefault(pid);
            var direct = directByProduct.GetValueOrDefault(pid);
            var allocated = allocatedIndirect.GetValueOrDefault(pid);
            var gross = revenue - cost;
            var afterDirect = gross - direct;
            var withAllocated = afterDirect - allocated;

            var hasMetrics = revenue != 0m || qty != 0m || cost != 0m || direct != 0m || allocated != 0m;
            var textQuery = !string.IsNullOrWhiteSpace(query.Text);
            if (!matchingIds.Contains(pid))
                continue;
            if (!hasMetrics && !textQuery)
                continue;

            var unitId = unitByProduct.GetValueOrDefault(pid, product.UnitId);
            var unit = units.GetValueOrDefault(unitId) ?? units.GetValueOrDefault(product.UnitId);
            var margin = revenue == 0m ? (decimal?)null : gross / revenue * 100m;
            rows.Add(new ProductProfitabilityRow
            {
                ProductId = pid,
                Sku = product.Sku,
                Name = product.Name,
                UnitId = unit?.Id ?? product.UnitId,
                UnitShortName = unit?.ShortName ?? string.Empty,
                QuantitySold = qty,
                Revenue = revenue,
                Cost = cost,
                GrossProfit = gross,
                GrossMarginPercent = margin,
                DirectExpenses = direct,
                ProfitAfterDirect = afterDirect,
                AllocatedIndirect = allocated,
                ProfitWithAllocated = withAllocated,
                ProfitWithAllocatedMarginPercent = revenue == 0m ? null : withAllocated / revenue * 100m,
                IsNegativeMargin = (margin is decimal m && m < 0m) || afterDirect < 0m
            });
        }

        rows = query.Sort switch
        {
            ProductProfitabilitySort.RevenueDesc => rows
                .OrderByDescending(r => r.Revenue).ThenBy(r => r.Sku, StringComparer.Ordinal).ToList(),
            ProductProfitabilitySort.GrossProfitDesc => rows
                .OrderByDescending(r => r.GrossProfit).ThenBy(r => r.Sku, StringComparer.Ordinal).ToList(),
            ProductProfitabilitySort.MarginDesc => rows
                .OrderByDescending(r => r.GrossMarginPercent ?? decimal.MinValue)
                .ThenBy(r => r.Sku, StringComparer.Ordinal).ToList(),
            _ => rows
                .OrderByDescending(r => r.ProfitAfterDirect).ThenBy(r => r.Sku, StringComparer.Ordinal).ToList()
        };

        var total = rows.Count;
        var pageRows = rows.Skip(skip).Take(take).ToList();
        return new ProductProfitabilityResult
        {
            Rows = pageRows,
            TotalCount = total,
            HasMore = skip + pageRows.Count < total,
            TotalRevenue = rows.Sum(r => r.Revenue),
            TotalCost = rows.Sum(r => r.Cost),
            TotalGrossProfit = rows.Sum(r => r.GrossProfit),
            TotalDirectExpenses = rows.Sum(r => r.DirectExpenses),
            TotalProfitAfterDirect = rows.Sum(r => r.ProfitAfterDirect),
            TotalIndirectExpenses = indirectTotal,
            TotalAllocatedIndirect = rows.Sum(r => r.AllocatedIndirect),
            TotalProfitWithAllocated = rows.Sum(r => r.ProfitWithAllocated),
            UnallocatedVariableExpenses = unallocatedVariable,
            UnallocatedIndirectExpenses = unallocatedIndirect,
            TotalProfitAfterAllExpenses = rows.Sum(r => r.ProfitWithAllocated) -
                                          unallocatedVariable - unallocatedIndirect
        };
    }

    private static Dictionary<int, decimal> AllocateByWeights(
        decimal amount, IReadOnlyList<(int ProductId, decimal Weight)> weights)
    {
        var result = new Dictionary<int, decimal>();
        if (amount == 0m || weights.Count == 0)
            return result;

        var totalWeight = weights.Sum(x => x.Weight);
        if (totalWeight == 0m)
        {
            var each = Math.Round(amount / weights.Count, 2, MidpointRounding.AwayFromZero);
            var allocatedEven = 0m;
            foreach (var (pid, _) in weights)
            {
                result[pid] = result.GetValueOrDefault(pid) + each;
                allocatedEven += each;
            }
            var remainderEven = amount - allocatedEven;
            if (remainderEven != 0m)
                result[weights[0].ProductId] += remainderEven;
            return result;
        }

        decimal allocated = 0m;
        foreach (var (pid, weight) in weights)
        {
            var share = Math.Round(amount * weight / totalWeight, 2, MidpointRounding.AwayFromZero);
            result[pid] = result.GetValueOrDefault(pid) + share;
            allocated += share;
        }

        var remainder = amount - allocated;
        if (remainder != 0m)
        {
            var maxPid = weights
                .OrderByDescending(x => x.Weight)
                .ThenBy(x => x.ProductId)
                .First().ProductId;
            result[maxPid] += remainder;
        }
        return result;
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
                    UnitId = unit?.Id ?? 0,
                    UnitOkeiCode = unit?.OkeiCode ?? string.Empty,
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
            .OrderBy(r => r.DocDate)
            .ThenBy(r => r.LotNumber)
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
        var lots = (await uow.Lots.GetAllAsync(ct)).ToDictionary(l => l.Id);
        var reversalByOriginalId = movements
            .Where(m => m.ReversalOfMovementId is int)
            .GroupBy(m => m.ReversalOfMovementId!.Value)
            .ToDictionary(g => g.Key, g => g.First().Id);
        var reversedOriginalIds = reversalByOriginalId.Keys.ToHashSet();

        Dictionary<(int SaleId, int LineId), decimal> revenueByLine = new();
        if (movements.Any(m => m.DocType == DocumentType.Sale))
        {
            foreach (var sale in await uow.Sales.GetAllAsync(ct))
            {
                foreach (var line in sale.Lines)
                    revenueByLine[(sale.Id, line.Id)] = line.Amount;
            }
        }

        return movements
            .OrderBy(m => m.DocDate).ThenBy(m => m.Id)
            .Select(m =>
            {
                var product = lookups.Product(m.ProductId);
                var unit = lookups.UnitFor(product, 0);
                decimal? revenue = m.DocType == DocumentType.Sale &&
                                   revenueByLine.TryGetValue((m.DocumentId, m.DocLineId), out var lineRevenue)
                    ? lineRevenue
                    : null;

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
                    UnitId = unit?.Id ?? 0,
                    UnitOkeiCode = unit?.OkeiCode ?? string.Empty,
                    UnitShortName = unit?.ShortName ?? string.Empty,
                    LotId = m.LotId,
                    LotNumber = m.LotId is int directLotId ? lookups.LotNumber(directLotId) : null,
                    Quantity = m.Quantity,
                    Amount = m.Amount,
                    CreatedAt = m.CreatedAt,
                    IsReversal = m.IsReversal,
                    Revenue = revenue,
                    ReversalOfMovementId = m.ReversalOfMovementId,
                    ReversedByMovementId = reversalByOriginalId.ContainsKey(m.Id) ? reversalByOriginalId[m.Id] : null,
                    IsReversed = reversedOriginalIds.Contains(m.Id),
                    Allocations = m.Consumptions
                        .OrderBy(c => c.Id)
                        .Select(c => new MovementLotAllocation
                        {
                            LotId = c.LotId,
                            LotNumber = lookups.LotNumber(c.LotId),
                            LotDocDate = lots.GetValueOrDefault(c.LotId)?.DocDate ?? default,
                            Quantity = c.Quantity,
                            UnitCost = c.UnitCost,
                            Amount = c.Amount,
                            IsReversal = m.IsReversal
                        })
                        .ToList()
                };
            })
            .ToList();
    }

    /// <summary>
    /// Итоги регистра. Сторно-пары исключаются из обычных оборотов и показываются отдельно;
    /// количества агрегируются только внутри одной единицы измерения (ОКЕИ).
    /// </summary>
    public static MovementSummary SummarizeMovements(IReadOnlyList<MovementListItem> rows)
    {
        var reversedOriginalIds = rows
            .Where(r => r.ReversalOfMovementId is int)
            .Select(r => r.ReversalOfMovementId!.Value)
            .ToHashSet();

        bool IsStorno(MovementListItem m) =>
            m.IsReversal || m.IsReversed || reversedOriginalIds.Contains(m.Id);

        decimal inflow = 0m, outflow = 0m, reversalInflow = 0m, reversalOutflow = 0m;

        foreach (var row in rows)
        {
            var storno = IsStorno(row);
            if (row.Amount > 0m)
            {
                if (storno) reversalInflow += row.Amount;
                else inflow += row.Amount;
            }
            else if (row.Amount < 0m)
            {
                if (storno) reversalOutflow += row.Amount;
                else outflow += row.Amount;
            }
        }

        return new MovementSummary
        {
            InflowAmount = inflow,
            OutflowAmount = outflow,
            ReversalInflowAmount = reversalInflow,
            ReversalOutflowAmount = reversalOutflow,
            QuantityByUnit = GroupQuantities(rows.Select(r => new QuantityByUnit
            {
                UnitId = r.UnitId,
                OkeiCode = r.UnitOkeiCode,
                ShortName = r.UnitShortName,
                Quantity = r.Quantity
            }))
        };
    }

    /// <summary>Группирует количества по единице измерения; величины разных ОКЕИ никогда не складываются.</summary>
    public static List<QuantityByUnit> GroupQuantities(IEnumerable<QuantityByUnit> items)
    {
        return items
            .GroupBy(x => new { x.UnitId, x.OkeiCode, x.ShortName })
            .Select(g => new QuantityByUnit
            {
                UnitId = g.Key.UnitId,
                OkeiCode = g.Key.OkeiCode,
                ShortName = g.Key.ShortName,
                Quantity = g.Sum(x => x.Quantity)
            })
            .OrderBy(x => x.UnitId)
            .ThenBy(x => x.OkeiCode)
            .ToList();
    }

    // ---------------------------------------------------------------- Помощники

    private static async Task<Lookups> LoadLookupsAsync(IWmsUnitOfWork uow, CancellationToken ct)
    {
        var lots = (await uow.Lots.GetAllAsync(ct))
            .OrderBy(l => l.DocDate)
            .ThenBy(l => l.Id)
            .ToList();
        var lotNumbers = lots
            .Select((lot, index) => (lot.Id, Number: index + 1))
            .ToDictionary(x => x.Id, x => x.Number);

        return new Lookups
        {
            Warehouses = (await uow.Warehouses.GetAllAsync(ct)).ToDictionary(w => w.Id),
            Products = (await uow.Products.GetAllAsync(ct)).ToDictionary(p => p.Id),
            Units = (await uow.Units.GetAllAsync(ct)).ToDictionary(u => u.Id),
            LotNumbers = lotNumbers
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
                case DocumentType.Transfer:
                    foreach (var d in await uow.Transfers.GetAllAsync(ct))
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
        public Dictionary<int, (int DocId, string Number)> TransferByLine { get; } = new();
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

        foreach (var t in await uow.Transfers.GetAllAsync(ct))
        {
            foreach (var l in t.Lines)
                maps.TransferByLine[l.Id] = (t.Id, t.Number);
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
            LotNumber = lookups.LotNumber(lot.Id),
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
        else if (lot.TransferLineId is int transferLineId &&
                 sources.TransferByLine.TryGetValue(transferLineId, out var transfer))
        {
            row.SourceDocType = DocumentType.Transfer;
            row.SourceDocId = transfer.DocId;
            row.SourceDocNumber = transfer.Number;
        }

        return row;
    }
}
