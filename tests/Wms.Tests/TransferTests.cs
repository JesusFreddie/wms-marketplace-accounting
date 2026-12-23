using Wms.Application.Models;
using Wms.Domain.Entities;
using Wms.Domain.Enums;

namespace Wms.Tests;

public class TransferTests
{
    private static async Task<int> SaveTransferDraftAsync(
        WmsTestHost host, DateOnly date, int fromWarehouseId, int toWarehouseId, params DocumentLineInput[] lines)
    {
        var result = await host.Documents.SaveDraftAsync(DocumentType.Transfer, null, new DocumentInput
        {
            DocDate = date,
            WarehouseId = fromWarehouseId,
            WarehouseToId = toWarehouseId,
            Lines = lines.ToList()
        });
        Assert.True(result.IsSuccess, result.Error);
        return result.Value;
    }

    [Fact]
    public async Task Transfer_MovesStockBetweenWarehouses_PreservingTotalCost_AndLinksMovements()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        var receiptId = await host.ReceiptAsync(WmsTestHost.D(1), WmsTestHost.L(host.ProductOne, 10m, 100m));
        var sourceLotId = Assert.Single(await host.BalancesAsync(host.ProductOne)).Lot.Id;

        var transferId = await SaveTransferDraftAsync(
            host, WmsTestHost.D(2), host.WarehouseMain, host.WarehouseFbo,
            WmsTestHost.L(host.ProductOne, 4m));

        // Черновик не создаёт движений.
        Assert.Empty(await host.MovementsAsync(DocumentType.Transfer, transferId));

        var post = await host.Posting.PostAsync(DocumentType.Transfer, transferId);
        Assert.True(post.IsSuccess, post.Error);

        // Остаток на источнике уменьшился, на получателе увеличился.
        var mainBalance = Assert.Single(await host.BalancesAsync(host.ProductOne, host.WarehouseMain));
        var fboBalance = Assert.Single(await host.BalancesAsync(host.ProductOne, host.WarehouseFbo));
        Assert.Equal(6m, mainBalance.Quantity);
        Assert.Equal(600m, mainBalance.Amount);
        Assert.Equal(4m, fboBalance.Quantity);
        Assert.Equal(400m, fboBalance.Amount);

        // Суммарная себестоимость по складам не изменилась.
        Assert.Equal(1000m, mainBalance.Amount + fboBalance.Amount);
        Assert.Equal(1000m, (await host.Reports.GetStockAsync()).Sum(s => s.Amount));

        // Себестоимость перенесённой партии равна себестоимости списанной.
        Assert.Equal(100m, fboBalance.Lot.UnitCost);
        Assert.Equal(100m, mainBalance.Lot.UnitCost);
        Assert.Equal(4m, fboBalance.Lot.InitialQuantity);
        Assert.Equal(sourceLotId, Assert.Single(
            (await host.MovementsAsync(DocumentType.Transfer, transferId)).Single(m => m.Quantity < 0).Consumptions).LotId);

        // Пара движений: расход по источнику и приход на получателя с общей датой, документом и строкой.
        var movements = await host.MovementsAsync(DocumentType.Transfer, transferId);
        Assert.Equal(2, movements.Count);
        var outflow = movements.Single(m => m.Quantity < 0);
        var inflow = movements.Single(m => m.Quantity > 0);
        Assert.Equal(host.WarehouseMain, outflow.WarehouseId);
        Assert.Equal(-4m, outflow.Quantity);
        Assert.Equal(-400m, outflow.Amount);
        Assert.Null(outflow.LotId);
        Assert.Single(outflow.Consumptions);

        Assert.Equal(host.WarehouseFbo, inflow.WarehouseId);
        Assert.Equal(4m, inflow.Quantity);
        Assert.Equal(400m, inflow.Amount);
        Assert.Equal(fboBalance.Lot.Id, inflow.LotId);
        Assert.Equal(WmsTestHost.D(2), outflow.DocDate);
        Assert.Equal(WmsTestHost.D(2), inflow.DocDate);
        Assert.Equal(outflow.DocLineId, inflow.DocLineId);
        Assert.Equal(outflow.DocumentId, inflow.DocumentId);

        // Карточка документа и отчёты видят перемещение и источник партии.
        var details = await host.Queries.GetDetailsAsync(DocumentType.Transfer, transferId);
        Assert.NotNull(details);
        Assert.Equal("TRF-000001", details.Number);
        Assert.Equal("Основной склад", details.WarehouseName);
        Assert.Equal("ФБО склад", details.WarehouseToName);
        Assert.Equal(2, details.Movements.Count);
        Assert.Contains(details.Movements, m => m.WarehouseName == "Основной склад" && m.Quantity < 0);
        Assert.Contains(details.Movements, m => m.WarehouseName == "ФБО склад" && m.Quantity > 0);

        var lots = await host.Reports.GetLotsAsync(host.WarehouseFbo, host.ProductOne, onlyAvailable: false);
        var transferredLot = Assert.Single(lots);
        Assert.Equal(DocumentType.Transfer, transferredLot.SourceDocType);
        Assert.Equal(transferId, transferredLot.SourceDocId);
        Assert.Equal("TRF-000001", transferredLot.SourceDocNumber);

        var list = await host.Queries.GetListAsync(DocumentType.Transfer);
        var summary = Assert.Single(list);
        Assert.Equal("Основной склад → ФБО склад", summary.WarehouseName);
    }

    [Fact]
    public async Task Transfer_ConsumesMultipleLotsByFifo_AndPreservesCostLayersOnDestination()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        await host.ReceiptAsync(WmsTestHost.D(1), WmsTestHost.L(host.ProductOne, 10m, 100m));
        await host.ReceiptAsync(WmsTestHost.D(2), WmsTestHost.L(host.ProductOne, 10m, 120m));

        var transferId = await SaveTransferDraftAsync(
            host, WmsTestHost.D(3), host.WarehouseMain, host.WarehouseFbo,
            WmsTestHost.L(host.ProductOne, 15m));
        var post = await host.Posting.PostAsync(DocumentType.Transfer, transferId);
        Assert.True(post.IsSuccess, post.Error);

        var mainLots = await host.BalancesAsync(host.ProductOne, host.WarehouseMain);
        Assert.Equal(5m, mainLots.Sum(b => b.Quantity));
        Assert.Equal(600m, mainLots.Sum(b => b.Amount));
        Assert.Equal(0m, mainLots.Single(b => b.Lot.UnitCost == 100m).Quantity);

        var fboLots = (await host.BalancesAsync(host.ProductOne, host.WarehouseFbo))
            .OrderBy(b => b.Lot.UnitCost).ToList();
        Assert.Equal(2, fboLots.Count);
        Assert.Equal(10m, fboLots[0].Quantity);
        Assert.Equal(100m, fboLots[0].Lot.UnitCost);
        Assert.Equal(1000m, fboLots[0].Amount);
        Assert.Equal(5m, fboLots[1].Quantity);
        Assert.Equal(120m, fboLots[1].Lot.UnitCost);
        Assert.Equal(600m, fboLots[1].Amount);
        Assert.Equal(15m, fboLots.Sum(b => b.Quantity));
        Assert.Equal(1600m, fboLots.Sum(b => b.Amount));

        // Суммарная себестоимость по складам не изменилась (2200).
        Assert.Equal(2200m, mainLots.Sum(b => b.Amount) + fboLots.Sum(b => b.Amount));

        var movements = await host.MovementsAsync(DocumentType.Transfer, transferId);
        var outflow = movements.Single(m => m.Quantity < 0);
        Assert.Equal(-15m, outflow.Quantity);
        Assert.Equal(-1600m, outflow.Amount);
        Assert.Equal(2, outflow.Consumptions.Count);
        Assert.Equal(1600m, outflow.Consumptions.Sum(c => c.Amount));
        Assert.Equal(1000m, outflow.Consumptions.Where(c => c.UnitCost == 100m).Sum(c => c.Amount));
        Assert.Equal(600m, outflow.Consumptions.Where(c => c.UnitCost == 120m).Sum(c => c.Amount));

        var inflows = movements.Where(m => m.Quantity > 0).ToList();
        Assert.Equal(2, inflows.Count);
        Assert.Equal(1600m, inflows.Sum(m => m.Amount));
        Assert.Equal(15m, inflows.Sum(m => m.Quantity));
        Assert.All(inflows, m => Assert.Equal(host.WarehouseFbo, m.WarehouseId));
        Assert.Equal(outflow.DocLineId, inflows[0].DocLineId);
        Assert.All(inflows, m => Assert.Equal(outflow.DocDate, m.DocDate));
    }

    [Fact]
    public async Task Transfer_WithInsufficientStock_FailsAtomically_And_ReversalRestoresWarehouses()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        await host.ReceiptAsync(WmsTestHost.D(1), WmsTestHost.L(host.ProductOne, 10m, 100m));

        // Недостаток остатка — проведение отклоняется, движения не создаются.
        var failedId = await SaveTransferDraftAsync(
            host, WmsTestHost.D(2), host.WarehouseMain, host.WarehouseFbo,
            WmsTestHost.L(host.ProductOne, 11m));
        var failed = await host.Posting.PostAsync(DocumentType.Transfer, failedId);
        Assert.False(failed.IsSuccess);
        Assert.Contains("недостаточно", failed.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(await host.MovementsAsync(DocumentType.Transfer, failedId));
        Assert.Equal(10m, Assert.Single(await host.BalancesAsync(host.ProductOne)).Quantity);

        // Успешное перемещение и его сторно возвращают склады к исходному состоянию.
        var transferId = await SaveTransferDraftAsync(
            host, WmsTestHost.D(3), host.WarehouseMain, host.WarehouseFbo,
            WmsTestHost.L(host.ProductOne, 4m));
        var post = await host.Posting.PostAsync(DocumentType.Transfer, transferId);
        Assert.True(post.IsSuccess, post.Error);

        var reverse = await host.Posting.ReverseAsync(DocumentType.Transfer, transferId);
        Assert.True(reverse.IsSuccess, reverse.Error);

        var mainLots = await host.BalancesAsync(host.ProductOne, host.WarehouseMain);
        var fboLots = await host.BalancesAsync(host.ProductOne, host.WarehouseFbo);
        Assert.Equal(10m, mainLots.Sum(b => b.Quantity));
        Assert.Equal(1000m, mainLots.Sum(b => b.Amount));
        Assert.Equal(0m, fboLots.Sum(b => b.Quantity));
        Assert.Equal(0m, fboLots.Sum(b => b.Amount));

        var details = await host.Queries.GetDetailsAsync(DocumentType.Transfer, transferId);
        Assert.NotNull(details);
        Assert.True(details.IsReversed);
    }

    [Fact]
    public async Task Transfer_ValidatesWarehouses()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        var sameWarehouse = await host.Documents.SaveDraftAsync(DocumentType.Transfer, null, new DocumentInput
        {
            DocDate = WmsTestHost.D(1),
            WarehouseId = host.WarehouseMain,
            WarehouseToId = host.WarehouseMain,
            Lines = { WmsTestHost.L(host.ProductOne, 1m) }
        });
        Assert.False(sameWarehouse.IsSuccess);
        Assert.Contains("различаться", sameWarehouse.Error);

        var noDestination = await host.Documents.SaveDraftAsync(DocumentType.Transfer, null, new DocumentInput
        {
            DocDate = WmsTestHost.D(1),
            WarehouseId = host.WarehouseMain,
            Lines = { WmsTestHost.L(host.ProductOne, 1m) }
        });
        Assert.False(noDestination.IsSuccess);
        Assert.Contains("получатель", noDestination.Error, StringComparison.OrdinalIgnoreCase);
    }
}
