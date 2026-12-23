using Wms.Application.Models;
using Wms.Domain.Enums;

namespace Wms.Tests;

public class ReversalTests
{
    [Fact]
    public async Task Reversal_OfSale_RestoresLots_AddsReferenceMovements_And_NetsDashboard()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        var receiptId = await host.ReceiptAsync(WmsTestHost.D(1), WmsTestHost.L(host.ProductOne, 10m, 100m));
        var saleId = await host.SaleAsync(WmsTestHost.D(2), WmsTestHost.L(host.ProductOne, 6m, 200m));
        var lotId = Assert.Single(await host.BalancesAsync(host.ProductOne)).Lot.Id;

        var before = await host.DashboardAsync(WmsTestHost.D(1), WmsTestHost.D(5));
        Assert.Equal(1200m, before.Revenue);
        Assert.Equal(600m, before.Cogs);
        Assert.Equal(600m, before.GrossProfit);
        Assert.Equal(400m, before.InventoryValue);
        Assert.Equal(4m, before.InventoryQuantity);

        var reverse = await host.Posting.ReverseAsync(DocumentType.Sale, saleId);
        Assert.True(reverse.IsSuccess, reverse.Error);

        var details = await host.Queries.GetDetailsAsync(DocumentType.Sale, saleId);
        Assert.NotNull(details);
        Assert.Equal(DocumentStatus.Posted, details.Status);
        Assert.True(details.IsReversed);
        Assert.Equal(host.Clock.UtcNow, details.ReversedAt);

        var movements = (await host.MovementsAsync(DocumentType.Sale, saleId)).OrderBy(m => m.Id).ToList();
        Assert.Equal(2, movements.Count);
        var original = movements[0];
        var reversal = movements[1];
        Assert.False(original.IsReversal);
        Assert.Equal(-6m, original.Quantity);
        Assert.Equal(-600m, original.Amount);
        Assert.True(reversal.IsReversal);
        Assert.Equal(original.Id, reversal.ReversalOfMovementId);
        Assert.Equal(6m, reversal.Quantity);
        Assert.Equal(600m, reversal.Amount);
        Assert.Equal(host.Clock.UtcNow, reversal.CreatedAt);
        var restored = Assert.Single(reversal.Consumptions);
        Assert.Equal(original.Consumptions[0].LotId, restored.LotId);
        Assert.Equal(6m, restored.Quantity);
        Assert.Equal(600m, restored.Amount);

        var balance = Assert.Single(await host.BalancesAsync(host.ProductOne));
        Assert.Equal(lotId, balance.Lot.Id);
        Assert.Equal(10m, balance.Quantity);
        Assert.Equal(1000m, balance.Amount);
        Assert.Equal(0m, balance.NetConsumedQuantity);

        var after = await host.DashboardAsync(WmsTestHost.D(1), WmsTestHost.D(5));
        Assert.Equal(0m, after.Revenue);
        Assert.Equal(0m, after.Cogs);
        Assert.Equal(0m, after.GrossProfit);
        Assert.Equal(0m, after.MarginPercent);
        Assert.Equal(1000m, after.InventoryValue);
        Assert.Equal(10m, after.InventoryQuantity);

        var drills = new[]
        {
            (DrilldownMetrics.Revenue, 0m),
            (DrilldownMetrics.Cogs, 0m),
            (DrilldownMetrics.GrossProfit, 0m),
            (DrilldownMetrics.Margin, 0m)
        };
        foreach (var (metric, expected) in drills)
        {
            var drill = await host.DrillAsync(metric, WmsTestHost.D(1), WmsTestHost.D(5));
            Assert.Equal(expected, drill.Total);
            Assert.Empty(drill.Rows);
        }

        var inventoryDrill = await host.DrillAsync(DrilldownMetrics.InventoryValue, WmsTestHost.D(1), WmsTestHost.D(5));
        Assert.Equal(1000m, inventoryDrill.Total);
        Assert.Equal(1000m, inventoryDrill.Rows.Sum(r => r.Amount));
        Assert.Equal(3, inventoryDrill.Rows.Count); // приход + исходное списание + сторно

        var reverseAgain = await host.Posting.ReverseAsync(DocumentType.Sale, saleId);
        Assert.False(reverseAgain.IsSuccess);
        Assert.Contains("уже сторнирован", reverseAgain.Error);

        var repost = await host.Posting.PostAsync(DocumentType.Sale, saleId);
        Assert.False(repost.IsSuccess);
        Assert.Contains("черновик", repost.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Reversal_OfReceipt_IsBlockedWhileStockConsumed_AndWorksAfterSaleReversal()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        var receiptId = await host.ReceiptAsync(WmsTestHost.D(1), WmsTestHost.L(host.ProductOne, 10m, 100m));
        var saleId = await host.SaleAsync(WmsTestHost.D(2), WmsTestHost.L(host.ProductOne, 4m, 200m));

        var blocked = await host.Posting.ReverseAsync(DocumentType.Receipt, receiptId);
        Assert.False(blocked.IsSuccess);
        Assert.Contains("уже выбыл", blocked.Error);
        Assert.DoesNotContain(await host.MovementsAsync(DocumentType.Receipt, receiptId), m => m.IsReversal);

        var receiptDoc = await host.Queries.GetDetailsAsync(DocumentType.Receipt, receiptId);
        Assert.NotNull(receiptDoc);
        Assert.False(receiptDoc.IsReversed);

        Assert.True((await host.Posting.ReverseAsync(DocumentType.Sale, saleId)).IsSuccess);
        var reverseReceipt = await host.Posting.ReverseAsync(DocumentType.Receipt, receiptId);
        Assert.True(reverseReceipt.IsSuccess, reverseReceipt.Error);

        var receiptMovements = (await host.MovementsAsync(DocumentType.Receipt, receiptId)).OrderBy(m => m.Id).ToList();
        Assert.Equal(2, receiptMovements.Count);
        Assert.Equal(-10m, receiptMovements[1].Quantity);
        Assert.Equal(-1000m, receiptMovements[1].Amount);
        Assert.Equal(receiptMovements[0].Id, receiptMovements[1].ReversalOfMovementId);
        Assert.Equal(receiptMovements[0].LotId, receiptMovements[1].LotId);

        var balance = Assert.Single(await host.BalancesAsync(host.ProductOne));
        Assert.Equal(0m, balance.Quantity);
        Assert.Equal(0m, balance.Amount);

        var dashboard = await host.DashboardAsync(WmsTestHost.D(1), WmsTestHost.D(5));
        Assert.Equal(0m, dashboard.InventoryValue);
        Assert.Equal(0m, dashboard.InventoryQuantity);
        Assert.Equal(0m, dashboard.ReceiptAmount);
        Assert.Equal(0m, dashboard.Revenue);
        Assert.Equal(0m, dashboard.Cogs);
    }

    [Fact]
    public async Task Reversal_OfCapitalizationReturn_RemovesReturnedStock_And_IsIdempotent()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        await host.ReceiptAsync(WmsTestHost.D(1), WmsTestHost.L(host.ProductOne, 10m, 100m));
        await host.SaleAsync(WmsTestHost.D(2), WmsTestHost.L(host.ProductOne, 4m, 200m));
        var lotId = Assert.Single(await host.BalancesAsync(host.ProductOne)).Lot.Id;

        var capId = await host.CapitalizationAsync(
            WmsTestHost.D(3),
            WmsTestHost.L(host.ProductOne, 3m, lotId: lotId, returnToOriginalLot: true));

        var reverse = await host.Posting.ReverseAsync(DocumentType.Capitalization, capId);
        Assert.True(reverse.IsSuccess, reverse.Error);

        var capMovements = (await host.MovementsAsync(DocumentType.Capitalization, capId)).OrderBy(m => m.Id).ToList();
        Assert.Equal(2, capMovements.Count);
        Assert.Equal(3m, capMovements[0].Quantity);
        Assert.Equal(-3m, capMovements[1].Quantity);
        Assert.Equal(-300m, capMovements[1].Amount);
        Assert.Equal(capMovements[0].Id, capMovements[1].ReversalOfMovementId);
        Assert.Equal(lotId, capMovements[1].LotId);

        var balance = Assert.Single(await host.BalancesAsync(host.ProductOne));
        Assert.Equal(6m, balance.Quantity);
        Assert.Equal(600m, balance.Amount);
        Assert.Equal(4m, balance.NetConsumedQuantity);

        var dashboard = await host.DashboardAsync(WmsTestHost.D(1), WmsTestHost.D(5));
        Assert.Equal(0m, dashboard.CapitalizationAmount);
        Assert.Equal(600m, dashboard.InventoryValue);
        Assert.Equal(400m, dashboard.Cogs);

        var again = await host.Posting.ReverseAsync(DocumentType.Capitalization, capId);
        Assert.False(again.IsSuccess);
        Assert.Contains("уже сторнирован", again.Error);
    }

    [Fact]
    public async Task Reverse_And_Post_RequireValidDocumentStatus()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        var draftId = await host.CreateDraftAsync(
            DocumentType.Receipt, WmsTestHost.D(1), host.WarehouseMain,
            WmsTestHost.L(host.ProductOne, 1m, 10m));

        var reverseDraft = await host.Posting.ReverseAsync(DocumentType.Receipt, draftId);
        Assert.False(reverseDraft.IsSuccess);
        Assert.Contains("только проведённый", reverseDraft.Error);

        var missing = await host.Posting.PostAsync(DocumentType.Sale, 9999);
        Assert.False(missing.IsSuccess);
        Assert.Contains("не найден", missing.Error);
    }
}
