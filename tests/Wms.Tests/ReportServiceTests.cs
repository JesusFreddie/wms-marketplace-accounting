using Wms.Application.Models;
using Wms.Domain.Enums;

namespace Wms.Tests;

public class ReportServiceTests
{
    private sealed class Scenario
    {
        public required WmsTestHost Host { get; init; }
        public int MainP1LotId { get; init; }
    }

    private static async Task<Scenario> BuildScenarioAsync()
    {
        var host = new WmsTestHost();
        await host.InitializeAsync();

        // D1: приход на основной склад (два товара).
        await host.ReceiptAsync(
            WmsTestHost.D(1),
            WmsTestHost.L(host.ProductOne, 10m, 100m),
            WmsTestHost.L(host.ProductTwo, 10m, 50m));

        // D2: приход на ФБО.
        await host.ReceiptAsync(
            WmsTestHost.D(2), host.WarehouseFbo,
            WmsTestHost.L(host.ProductOne, 5m, 120m));

        // D3: продажи на основном складе.
        await host.SaleAsync(
            WmsTestHost.D(3),
            WmsTestHost.L(host.ProductOne, 4m, 300m),
            WmsTestHost.L(host.ProductTwo, 1m, 60m));

        // D3: продажа на ФБО.
        await host.SaleAsync(
            WmsTestHost.D(3), host.WarehouseFbo,
            WmsTestHost.L(host.ProductOne, 2m, 350m));

        // D3: ошибочная продажа на основном складе, затем сторно — не должна влиять на показатели.
        var reversedSaleId = await host.SaleAsync(
            WmsTestHost.D(3),
            WmsTestHost.L(host.ProductOne, 1m, 300m));
        var reverse = await host.Posting.ReverseAsync(DocumentType.Sale, reversedSaleId);
        Assert.True(reverse.IsSuccess, reverse.Error);

        // D5: списание, расход и оприходование на основном складе.
        await host.WriteOffAsync(WmsTestHost.D(5), WmsTestHost.L(host.ProductOne, 1m));
        await host.IssueAsync(WmsTestHost.D(5), WmsTestHost.L(host.ProductOne, 1m));
        await host.CapitalizationAsync(WmsTestHost.D(5), WmsTestHost.L(host.ProductOne, 2m, 130m));

        var lotId = (await host.BalancesAsync(host.ProductOne)).OrderBy(b => b.Lot.Id).First().Lot.Id;
        return new Scenario { Host = host, MainP1LotId = lotId };
    }

    [Fact]
    public async Task Dashboard_ComputesAllMetrics_ForPeriodAndWarehouse()
    {
        var scenario = await BuildScenarioAsync();
        var h = scenario.Host;
        await using var _ = h;

        var main = await h.DashboardAsync(WmsTestHost.D(1), WmsTestHost.D(5), h.WarehouseMain);

        Assert.Equal(1260m, main.Revenue);
        Assert.Equal(450m, main.Cogs);
        Assert.Equal(810m, main.GrossProfit);
        Assert.Equal(810m / 1260m * 100m, main.MarginPercent);
        Assert.Equal(100m, main.WriteOffCost);
        Assert.Equal(100m, main.IssueCost);
        Assert.Equal(260m, main.CapitalizationAmount);
        Assert.Equal(1500m, main.ReceiptAmount);
        Assert.Equal(1110m, main.InventoryValue);
        Assert.Equal(15m, main.InventoryQuantity);
        Assert.Equal("Основной склад", main.WarehouseLabel);
        Assert.Equal(WmsTestHost.D(1), main.From);
        Assert.Equal(WmsTestHost.D(5), main.To);

        // Склад ФБО.
        var fbo = await h.DashboardAsync(WmsTestHost.D(1), WmsTestHost.D(6), h.WarehouseFbo);
        Assert.Equal(700m, fbo.Revenue);
        Assert.Equal(240m, fbo.Cogs);
        Assert.Equal(460m, fbo.GrossProfit);
        Assert.Equal(460m / 700m * 100m, fbo.MarginPercent);
        Assert.Equal(0m, fbo.WriteOffCost);
        Assert.Equal(0m, fbo.IssueCost);
        Assert.Equal(0m, fbo.CapitalizationAmount);
        Assert.Equal(600m, fbo.ReceiptAmount);
        Assert.Equal(360m, fbo.InventoryValue);
        Assert.Equal(3m, fbo.InventoryQuantity);

        // Все склады: суммы складов.
        var all = await h.DashboardAsync(WmsTestHost.D(1), WmsTestHost.D(6), null);
        Assert.Equal(1960m, all.Revenue);
        Assert.Equal(690m, all.Cogs);
        Assert.Equal(1270m, all.GrossProfit);
        Assert.Equal(1470m, all.InventoryValue);
        Assert.Equal(18m, all.InventoryQuantity);

        // Период без продаж, но остаток на конец периода считается по всем движениям до To.
        var quiet = await h.DashboardAsync(WmsTestHost.D(4), WmsTestHost.D(4), h.WarehouseMain);
        Assert.Equal(0m, quiet.Revenue);
        Assert.Equal(0m, quiet.Cogs);
        Assert.Equal(0m, quiet.GrossProfit);
        Assert.Equal(0m, quiet.MarginPercent);
        Assert.Equal(0m, quiet.WriteOffCost);
        Assert.Equal(1050m, quiet.InventoryValue);
        Assert.Equal(15m, quiet.InventoryQuantity);

        // Один день продаж.
        var salesDay = await h.DashboardAsync(WmsTestHost.D(3), WmsTestHost.D(3), h.WarehouseMain);
        Assert.Equal(1260m, salesDay.Revenue);
        Assert.Equal(450m, salesDay.Cogs);
        Assert.Equal(810m, salesDay.GrossProfit);
        // Остаток на конец D3 (до D5-операций).
        Assert.Equal(1050m, salesDay.InventoryValue);
    }

    [Fact]
    public async Task Dashboard_ChartBuckets_SumToPeriodMetrics_And_WarehouseStocksMatch()
    {
        var scenario = await BuildScenarioAsync();
        var h = scenario.Host;
        await using var _ = h;

        var data = await h.DashboardAsync(WmsTestHost.D(1), WmsTestHost.D(5), h.WarehouseMain);
        Assert.NotEmpty(data.Chart);
        Assert.Equal(data.Revenue, data.Chart.Sum(p => p.Revenue));
        Assert.Equal(data.Cogs, data.Chart.Sum(p => p.Cogs));
        Assert.Equal(data.GrossProfit, data.Chart.Sum(p => p.GrossProfit));
        Assert.All(data.Chart, p => Assert.Equal(p.Revenue - p.Cogs, p.GrossProfit));

        var stock = Assert.Single(data.WarehouseStocks);
        Assert.Equal(h.WarehouseMain, stock.WarehouseId);
        Assert.Equal(data.InventoryValue, stock.Amount);
        Assert.Equal(data.InventoryQuantity, stock.Quantity);

        // Длинный период переключает группировку на месяцы и не ломает суммы.
        var longPeriod = await h.DashboardAsync(new DateOnly(2025, 5, 1), new DateOnly(2026, 1, 31), h.WarehouseMain);
        Assert.Contains("месяцам", longPeriod.ChartSubtitle);
        Assert.Equal(data.Revenue, longPeriod.Revenue);
        Assert.Equal(longPeriod.Revenue, longPeriod.Chart.Sum(p => p.Revenue));
    }

    [Fact]
    public async Task Drilldown_ForEveryMetric_MatchesDashboardTotal_AndRowSums()
    {
        var scenario = await BuildScenarioAsync();
        var h = scenario.Host;
        await using var _ = h;

        var from = WmsTestHost.D(1);
        var to = WmsTestHost.D(5);
        var dash = await h.DashboardAsync(from, to, h.WarehouseMain);

        var revenue = await h.DrillAsync(DrilldownMetrics.Revenue, from, to, h.WarehouseMain);
        Assert.Equal(dash.Revenue, revenue.Total);
        Assert.Equal(dash.Revenue, revenue.Rows.Sum(r => r.Amount));
        Assert.Equal(2, revenue.Rows.Count);
        Assert.All(revenue.Rows, r => Assert.Equal(DocumentType.Sale, r.DocType));
        Assert.Contains(revenue.Rows, r => r.Amount == 1200m && r.Quantity == 4m);
        Assert.Contains(revenue.Rows, r => r.Amount == 60m && r.Quantity == 1m);

        var cogs = await h.DrillAsync(DrilldownMetrics.Cogs, from, to, h.WarehouseMain);
        Assert.Equal(dash.Cogs, cogs.Total);
        Assert.Equal(dash.Cogs, cogs.Rows.Sum(r => r.Amount));
        Assert.All(cogs.Rows, r => Assert.NotNull(r.LotId));
        Assert.Contains(cogs.Rows, r => r.Amount == 400m && r.Quantity == 4m);
        Assert.Contains(cogs.Rows, r => r.Amount == 50m && r.Quantity == 1m);

        var gross = await h.DrillAsync(DrilldownMetrics.GrossProfit, from, to, h.WarehouseMain);
        Assert.Equal(dash.GrossProfit, gross.Total);
        Assert.Equal(dash.GrossProfit, gross.Rows.Sum(r => r.Profit ?? 0m));
        Assert.Equal(dash.Revenue, gross.Rows.Sum(r => r.Revenue ?? 0m));
        Assert.Equal(dash.Cogs, gross.Rows.Sum(r => r.Cost ?? 0m));
        Assert.True(gross.ShowProfitColumns);

        var margin = await h.DrillAsync(DrilldownMetrics.Margin, from, to, h.WarehouseMain);
        Assert.True(margin.TotalIsPercent);
        Assert.Equal(dash.MarginPercent, margin.Total);
        Assert.Equal(dash.GrossProfit, margin.Rows.Sum(r => r.Profit ?? 0m));

        var inventoryValue = await h.DrillAsync(DrilldownMetrics.InventoryValue, from, to, h.WarehouseMain);
        Assert.Equal(dash.InventoryValue, inventoryValue.Total);
        Assert.Equal(dash.InventoryValue, inventoryValue.Rows.Sum(r => r.Amount));
        Assert.Contains(inventoryValue.Rows, r => r.Operation.Contains("сторно"));

        var inventoryQty = await h.DrillAsync(DrilldownMetrics.InventoryQuantity, from, to, h.WarehouseMain);
        Assert.Equal(dash.InventoryQuantity, inventoryQty.Total);
        Assert.Equal(dash.InventoryQuantity, inventoryQty.Rows.Sum(r => r.Quantity));

        var writeOff = await h.DrillAsync(DrilldownMetrics.WriteOff, from, to, h.WarehouseMain);
        Assert.Equal(dash.WriteOffCost, writeOff.Total);
        Assert.Equal(dash.WriteOffCost, writeOff.Rows.Sum(r => r.Amount));
        Assert.Contains(writeOff.Rows, r => r.Note?.Contains("Повреждение") == true || r.Note?.Contains("Бой") == true);

        var issue = await h.DrillAsync(DrilldownMetrics.Issue, from, to, h.WarehouseMain);
        Assert.Equal(dash.IssueCost, issue.Total);
        Assert.Equal(dash.IssueCost, issue.Rows.Sum(r => r.Amount));

        var cap = await h.DrillAsync(DrilldownMetrics.Capitalization, from, to, h.WarehouseMain);
        Assert.Equal(dash.CapitalizationAmount, cap.Total);
        Assert.Equal(dash.CapitalizationAmount, cap.Rows.Sum(r => r.Amount));

        var receipts = await h.DrillAsync(DrilldownMetrics.Receipts, from, to, h.WarehouseMain);
        Assert.Equal(dash.ReceiptAmount, receipts.Total);
        Assert.Equal(dash.ReceiptAmount, receipts.Rows.Sum(r => r.Amount));
        Assert.All(receipts.Rows, r => Assert.NotNull(r.LotId));
    }

    [Fact]
    public async Task Drilldown_RespectsWarehouseFilter()
    {
        var scenario = await BuildScenarioAsync();
        var h = scenario.Host;
        await using var _ = h;

        var revenue = await h.DrillAsync(DrilldownMetrics.Revenue, WmsTestHost.D(1), WmsTestHost.D(6), h.WarehouseFbo);
        Assert.Equal(700m, revenue.Total);
        Assert.Single(revenue.Rows);
        Assert.All(revenue.Rows, r => Assert.Equal("ФБО склад", r.WarehouseName));

        var cogs = await h.DrillAsync(DrilldownMetrics.Cogs, WmsTestHost.D(1), WmsTestHost.D(6), h.WarehouseFbo);
        Assert.Equal(240m, cogs.Total);
        Assert.All(cogs.Rows, r => Assert.Equal("ФБО склад", r.WarehouseName));

        var unknown = await Assert.ThrowsAsync<Wms.Domain.Rules.DomainException>(() =>
            h.DrillAsync("unknown-metric", WmsTestHost.D(1), WmsTestHost.D(6)));
        Assert.Contains("Неизвестный показатель", unknown.Message);
    }

    [Fact]
    public async Task StockReport_LotsReport_And_LotDetails_AreConsistentWithRegister()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        var receipt1 = await host.ReceiptAsync(WmsTestHost.D(1), WmsTestHost.L(host.ProductOne, 10m, 100m));
        var receipt2 = await host.ReceiptAsync(WmsTestHost.D(2), WmsTestHost.L(host.ProductOne, 10m, 120m));
        var saleId = await host.SaleAsync(WmsTestHost.D(3), WmsTestHost.L(host.ProductOne, 15m, 200m));

        var stock = await host.Reports.GetStockAsync();
        var row = Assert.Single(stock);
        Assert.Equal(host.WarehouseMain, row.WarehouseId);
        Assert.Equal(host.ProductOne, row.ProductId);
        Assert.Equal(5m, row.Quantity);
        Assert.Equal(600m, row.Amount);
        Assert.Equal("шт", row.UnitShortName);

        // Только партии с остатком.
        var available = await host.Reports.GetLotsAsync(onlyAvailable: true);
        var lot2Row = Assert.Single(available);
        Assert.Equal(10m, lot2Row.InitialQuantity);
        Assert.Equal(5m, lot2Row.Quantity);
        Assert.Equal(600m, lot2Row.Amount);
        Assert.Equal(120m, lot2Row.UnitCost);
        Assert.Equal(DocumentType.Receipt, lot2Row.SourceDocType);
        Assert.Equal(receipt2, lot2Row.SourceDocId);
        Assert.Equal("REC-000002", lot2Row.SourceDocNumber);

        var allLots = (await host.Reports.GetLotsAsync(onlyAvailable: false)).OrderBy(l => l.LotId).ToList();
        Assert.Equal(2, allLots.Count);
        Assert.Equal(0m, allLots[0].Quantity);
        Assert.Equal(0m, allLots[0].Amount);
        Assert.Equal(receipt1, allLots[0].SourceDocId);
        Assert.Equal("REC-000001", allLots[0].SourceDocNumber);

        // Детализация второй партии: приход 10 и списание 5 по FIFO.
        var lot2 = await host.Reports.GetLotDetailsAsync(allLots[1].LotId);
        Assert.NotNull(lot2);
        Assert.Equal(2, lot2.Events.Count);
        Assert.Equal(10m, lot2.DirectQuantity);
        Assert.Equal(1200m, lot2.DirectAmount);
        Assert.Equal(5m, lot2.NetConsumedQuantity);
        Assert.Equal(600m, lot2.NetConsumedAmount);
        Assert.Equal(lot2.Lot.Quantity, lot2.Events.Sum(e => e.QuantityEffect));
        Assert.Equal(lot2.Lot.Amount, lot2.Events.Sum(e => e.AmountEffect));
        var receiptEvent = lot2.Events.Single(e => e.Operation.StartsWith("Приход"));
        Assert.Equal(10m, receiptEvent.QuantityEffect);
        Assert.Equal(1200m, receiptEvent.AmountEffect);
        Assert.Equal(receipt2, receiptEvent.DocumentId);
        var saleEvent = lot2.Events.Single(e => e.DocType == DocumentType.Sale);
        Assert.Equal(-5m, saleEvent.QuantityEffect);
        Assert.Equal(-600m, saleEvent.AmountEffect);
        Assert.Equal(saleId, saleEvent.DocumentId);

        // Первая партия израсходована полностью.
        var lot1 = await host.Reports.GetLotDetailsAsync(allLots[0].LotId);
        Assert.NotNull(lot1);
        Assert.Equal(2, lot1.Events.Count);
        Assert.Equal(0m, lot1.Events.Sum(e => e.QuantityEffect));
        Assert.Equal(0m, lot1.Events.Sum(e => e.AmountEffect));
        Assert.Equal(10m, lot1.NetConsumedQuantity);

        // Регистр движений: фильтры по типу и периоду.
        var allMovements = await host.Reports.GetMovementsAsync(WmsTestHost.D(1), WmsTestHost.D(3), null, null);
        Assert.Equal(3, allMovements.Count);
        Assert.Equal(5m, allMovements.Sum(m => m.Quantity));
        Assert.Equal(600m, allMovements.Sum(m => m.Amount));
        Assert.All(allMovements, m => Assert.False(m.IsReversal));
        Assert.Contains(allMovements, m => m.DocumentNumber == "REC-000001");
        Assert.Contains(allMovements, m => m.DocumentNumber == "SALE-000001");

        var receiptMovements = await host.Reports.GetMovementsAsync(WmsTestHost.D(1), WmsTestHost.D(3), null, DocumentType.Receipt);
        Assert.Equal(2, receiptMovements.Count);
        Assert.All(receiptMovements, m => Assert.Equal(DocumentType.Receipt, m.DocType));

        var onlyDay2 = await host.Reports.GetMovementsAsync(WmsTestHost.D(2), WmsTestHost.D(2), null, null);
        var single = Assert.Single(onlyDay2);
        Assert.Equal(10m, single.Quantity);
        Assert.Equal(1200m, single.Amount);

        Assert.Null(await host.Reports.GetLotDetailsAsync(9999));
    }
}
