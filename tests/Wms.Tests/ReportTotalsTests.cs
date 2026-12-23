using Wms.Application.Models;
using Wms.Application.Services;
using Wms.Domain.Enums;
using Wms.Infrastructure.Persistence;

namespace Wms.Tests;

public class ReportTotalsTests
{
    [Fact]
    public async Task DemoSeed_RegisterSummary_ExcludesReversalPairsFromTurnover_AndReconcilesWithRegister()
    {
        await using var host = new WmsTestHost();
        var seeder = new DemoDataSeeder(host.Catalog, host.Documents, host.Posting, host.UowFactory, host.Clock);
        await seeder.SeedAsync();

        var today = DateOnly.FromDateTime(host.Clock.UtcNow.UtcDateTime);
        var rows = await host.Reports.GetMovementsAsync(new DateOnly(2000, 1, 1), today, null, null);
        var summary = ReportService.SummarizeMovements(rows);

        // Обороты без сторно-пары должны совпадать с суммой приходных и расходных документов сида.
        Assert.Equal(2_492_894.10m, summary.InflowAmount);
        Assert.Equal(-139_290m, summary.OutflowAmount);
        Assert.Equal(2_250m, summary.ReversalInflowAmount);
        Assert.Equal(-2_250m, summary.ReversalOutflowAmount);

        // Сальдо не меняется ни от исключения сторно, ни от разнесения итогов.
        Assert.Equal(2_353_604.10m, summary.BalanceAmount);
        Assert.Equal(rows.Sum(r => r.Amount), summary.BalanceAmount);

        // Сумма строк итогов сходится с суммой движений регистра.
        Assert.Equal(
            rows.Sum(r => r.Amount),
            summary.InflowAmount + summary.OutflowAmount +
            summary.ReversalInflowAmount + summary.ReversalOutflowAmount);

        // Сторно-пара помечена в обе стороны.
        Assert.Contains(rows, r => r.IsReversal && r.ReversalOfMovementId is int);
        Assert.Contains(rows, r => r.IsReversed);
        var reversedOriginal = rows.Single(r => r.IsReversed);
        var reversal = rows.Single(r => r.ReversalOfMovementId == reversedOriginal.Id);
        Assert.Equal(-reversedOriginal.Amount, reversal.Amount);
        Assert.Equal(-reversedOriginal.Quantity, reversal.Quantity);
    }

    [Fact]
    public async Task Register_ReversalIsExcludedFromInflowAndOutflow_AndShownSeparately()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        await host.ReceiptAsync(WmsTestHost.D(1), WmsTestHost.L(host.ProductOne, 10m, 100m));
        var saleId = await host.SaleAsync(WmsTestHost.D(2), WmsTestHost.L(host.ProductOne, 2m, 300m));
        var normalSaleId = await host.SaleAsync(WmsTestHost.D(3), WmsTestHost.L(host.ProductOne, 1m, 300m));

        var reverse = await host.Posting.ReverseAsync(DocumentType.Sale, saleId);
        Assert.True(reverse.IsSuccess, reverse.Error);

        var rows = await host.Reports.GetMovementsAsync(WmsTestHost.D(1), WmsTestHost.D(5), null, null);
        var summary = ReportService.SummarizeMovements(rows);

        // Обычный приход 1000, обычный расход —100 (себестоимость 1 шт по FIFO);
        // сторно-пара 200/-200 (себестоимость 2 шт) в оборотах не участвует.
        Assert.Equal(1000m, summary.InflowAmount);
        Assert.Equal(-100m, summary.OutflowAmount);
        Assert.Equal(200m, summary.ReversalInflowAmount);
        Assert.Equal(-200m, summary.ReversalOutflowAmount);
        Assert.Equal(900m, summary.BalanceAmount);
        Assert.Equal(rows.Sum(r => r.Amount), summary.BalanceAmount);
        Assert.DoesNotContain(rows, r => r.Id == 999_999);
        Assert.Equal(2, rows.Count(r => r.DocType == DocumentType.Sale && r.DocumentId == saleId));
        Assert.Contains(rows, r => r.DocType == DocumentType.Sale && r.DocumentId == normalSaleId && !r.IsReversal);
    }

    [Fact]
    public async Task Movements_ExposeLotAllocationsAndTwoWayReversalLinks()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        await host.ReceiptAsync(WmsTestHost.D(1), WmsTestHost.L(host.ProductOne, 10m, 100m));
        await host.ReceiptAsync(WmsTestHost.D(2), WmsTestHost.L(host.ProductOne, 10m, 120m));
        var saleId = await host.SaleAsync(WmsTestHost.D(3), WmsTestHost.L(host.ProductOne, 15m, 200m));

        var rows = await host.Reports.GetMovementsAsync(WmsTestHost.D(1), WmsTestHost.D(3), null, DocumentType.Sale);
        var saleMovement = Assert.Single(rows);
        Assert.Equal(2, saleMovement.Allocations.Count);

        var first = saleMovement.Allocations.Single(a => a.UnitCost == 100m);
        Assert.Equal(10m, first.Quantity);
        Assert.Equal(1000m, first.Amount);
        var second = saleMovement.Allocations.Single(a => a.UnitCost == 120m);
        Assert.Equal(5m, second.Quantity);
        Assert.Equal(600m, second.Amount);

        // Сумма по партиям равна сумме движения.
        Assert.Equal(Math.Abs(saleMovement.Amount), saleMovement.Allocations.Sum(a => a.Amount));
        Assert.Equal(1600m, saleMovement.Allocations.Sum(a => a.Amount));

        var reverse = await host.Posting.ReverseAsync(DocumentType.Sale, saleId);
        Assert.True(reverse.IsSuccess, reverse.Error);

        var rowsAfter = await host.Reports.GetMovementsAsync(WmsTestHost.D(1), WmsTestHost.D(3), null, DocumentType.Sale);
        Assert.Equal(2, rowsAfter.Count);

        var original = rowsAfter.Single(r => r.Id == saleMovement.Id);
        var reversal = rowsAfter.Single(r => r.IsReversal);
        Assert.True(original.IsReversed);
        Assert.Equal(reversal.Id, original.ReversedByMovementId);
        Assert.Equal(original.Id, reversal.ReversalOfMovementId);
        Assert.False(reversal.IsReversed);

        // У сторно-строки видно, что именно восстановлено по партиям.
        Assert.Equal(2, reversal.Allocations.Count);
        Assert.All(reversal.Allocations, a => Assert.True(a.IsReversal));
        Assert.Equal(reversal.Amount, reversal.Allocations.Sum(a => a.Amount));
        Assert.Equal(1600m, reversal.Allocations.Sum(a => a.Amount));
    }

    [Fact]
    public async Task SaleMovement_ExposesRevenueForMargin_AndLotDisplayNumbersFollowDateOrder()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        await host.ReceiptAsync(WmsTestHost.D(1), WmsTestHost.L(host.ProductOne, 10m, 100m));
        await host.SaleAsync(WmsTestHost.D(2), WmsTestHost.L(host.ProductOne, 2m, 300m));

        var rows = await host.Reports.GetMovementsAsync(
            WmsTestHost.D(2), WmsTestHost.D(2), null, DocumentType.Sale);
        var movement = Assert.Single(rows);
        Assert.Equal(600m, movement.Revenue);
        Assert.Equal(-200m, movement.Amount);
        Assert.Null(movement.LotId);
        Assert.Equal(1, Assert.Single(movement.Allocations).LotNumber);

        // Партия, проведённая позже, но с более ранней датой документа, получает номер по дате.
        await host.ReceiptAsync(WmsTestHost.D(12), WmsTestHost.L(host.ProductOne, 10m, 120m));
        var capId = await host.CreateAndPostAsync(
            DocumentType.Capitalization, WmsTestHost.D(5), host.WarehouseMain,
            WmsTestHost.L(host.ProductOne, 2m, 150m));
        Assert.True(capId > 0);

        var lots = await host.Reports.GetLotsAsync(onlyAvailable: false);
        Assert.Equal(lots.OrderBy(l => l.DocDate).Select(l => l.LotId), lots.Select(l => l.LotId));
        Assert.Equal(new[] { 1, 2, 3 }, lots.Select(l => l.LotNumber).ToArray());

        var capLot = lots.Single(l => l.SourceDocType == DocumentType.Capitalization);
        var lateLot = lots.Single(l => l.DocDate == WmsTestHost.D(12));
        Assert.True(capLot.LotNumber < lateLot.LotNumber);
        Assert.True(capLot.LotId > lateLot.LotId, "Внутренний Id вставки не должен совпадать с номером по дате.");
    }

    [Fact]
    public async Task DemoSeed_LotsAreOrderedByDate_WithNonConflictingDisplayNumbers()
    {
        await using var host = new WmsTestHost();
        var seeder = new DemoDataSeeder(host.Catalog, host.Documents, host.Posting, host.UowFactory, host.Clock);
        await seeder.SeedAsync();

        var lots = await host.Reports.GetLotsAsync(onlyAvailable: false);
        Assert.True(lots.Count > 5);
        for (var i = 1; i < lots.Count; i++)
        {
            Assert.True(lots[i - 1].DocDate <= lots[i].DocDate,
                $"Партии должны идти по возрастанию даты: {lots[i - 1].DocDate} > {lots[i].DocDate}");
            Assert.True(lots[i - 1].LotNumber < lots[i].LotNumber,
                "Номера партий должны возрастать вместе с порядком строк.");
        }
    }

    [Fact]
    public async Task QuantityTotals_AreGroupedByOkei_AndNeverSummedAcrossUnits()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        await host.ReceiptAsync(
            WmsTestHost.D(1),
            WmsTestHost.L(host.ProductOne, 10m, 100m),
            WmsTestHost.L(host.ProductTwo, 37.5m, 200m));

        var rows = await host.Reports.GetMovementsAsync(WmsTestHost.D(1), WmsTestHost.D(1), null, null);
        var summary = ReportService.SummarizeMovements(rows);

        Assert.Equal(2, summary.QuantityByUnit.Count);
        var pcs = summary.QuantityByUnit.Single(q => q.OkeiCode == "796");
        Assert.Equal("шт", pcs.ShortName);
        Assert.Equal(10m, pcs.Quantity);
        var kg = summary.QuantityByUnit.Single(q => q.OkeiCode == "166");
        Assert.Equal("кг", kg.ShortName);
        Assert.Equal(37.5m, kg.Quantity);
        Assert.DoesNotContain(summary.QuantityByUnit, q => q.Quantity == 47.5m);

        // Дашборд отдаёт такую же разбивку по единицам.
        var dashboard = await host.DashboardAsync(WmsTestHost.D(1), WmsTestHost.D(1));
        Assert.Equal(2, dashboard.InventoryQuantityByUnit.Count);
        Assert.Equal(10m, dashboard.InventoryQuantityByUnit.Single(q => q.OkeiCode == "796").Quantity);
        Assert.Equal(37.5m, dashboard.InventoryQuantityByUnit.Single(q => q.OkeiCode == "166").Quantity);

        // Детализация количества запасов также содержит разбивку, а не одно смешанное число.
        var drill = await host.DrillAsync(DrilldownMetrics.InventoryQuantity, WmsTestHost.D(1), WmsTestHost.D(1));
        Assert.Equal(2, drill.QuantityByUnit.Count);
        Assert.Equal(10m, drill.QuantityByUnit.Single(q => q.OkeiCode == "796").Quantity);
        Assert.Equal(37.5m, drill.QuantityByUnit.Single(q => q.OkeiCode == "166").Quantity);
    }
}
