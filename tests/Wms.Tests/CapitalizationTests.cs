using Wms.Application.Models;
using Wms.Domain.Enums;

namespace Wms.Tests;

public class CapitalizationTests
{
    [Fact]
    public async Task Capitalization_CreatesNewLot_ByLinePrice()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        var capId = await host.CapitalizationAsync(
            WmsTestHost.D(3),
            WmsTestHost.L(host.ProductOne, 5m, 80m));

        var balance = Assert.Single(await host.BalancesAsync(host.ProductOne));
        Assert.Equal(80m, balance.Lot.UnitCost);
        Assert.Equal(5m, balance.Lot.InitialQuantity);
        Assert.Equal(5m, balance.Quantity);
        Assert.Equal(400m, balance.Amount);

        var movement = Assert.Single(await host.MovementsAsync(DocumentType.Capitalization, capId));
        Assert.Equal(balance.Lot.Id, movement.LotId);
        Assert.Equal(5m, movement.Quantity);
        Assert.Equal(400m, movement.Amount);

        var details = await host.Queries.GetDetailsAsync(DocumentType.Capitalization, capId);
        Assert.NotNull(details);
        Assert.Equal(balance.Lot.Id, details.Lines[0].LotId);
        Assert.Equal(400m, details.Lines[0].Amount);

        var dashboard = await host.DashboardAsync(WmsTestHost.D(1), WmsTestHost.D(5));
        Assert.Equal(400m, dashboard.CapitalizationAmount);
        Assert.Equal(400m, dashboard.InventoryValue);
    }

    [Fact]
    public async Task Capitalization_ReturnToOriginalLot_UsesLotCost_And_RespectsReturnCapacity()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        await host.ReceiptAsync(WmsTestHost.D(1), WmsTestHost.L(host.ProductOne, 10m, 100m));
        await host.SaleAsync(WmsTestHost.D(2), WmsTestHost.L(host.ProductOne, 4m, 200m));
        var lotId = Assert.Single(await host.BalancesAsync(host.ProductOne)).Lot.Id;

        // Возврат 3 из 4 списанных единиц в исходную партию по цене партии 100 ₽.
        var capId = await host.CapitalizationAsync(
            WmsTestHost.D(3),
            WmsTestHost.L(host.ProductOne, 3m, price: 0m, lotId: lotId, returnToOriginalLot: true));

        var balance = Assert.Single(await host.BalancesAsync(host.ProductOne));
        Assert.Equal(9m, balance.Quantity);
        Assert.Equal(900m, balance.Amount);
        Assert.Equal(4m, balance.NetConsumedQuantity);
        Assert.Equal(1m, balance.ReturnCapacity);

        var movement = Assert.Single(await host.MovementsAsync(DocumentType.Capitalization, capId));
        Assert.Equal(lotId, movement.LotId);
        Assert.Equal(3m, movement.Quantity);
        Assert.Equal(300m, movement.Amount);

        var details = await host.Queries.GetDetailsAsync(DocumentType.Capitalization, capId);
        Assert.NotNull(details);
        Assert.Equal(100m, details.Lines[0].Price);
        Assert.Equal(300m, details.Lines[0].Amount);
        Assert.Equal(lotId, details.Lines[0].LotId);

        // Вернуть больше, чем осталось нетто списанного, нельзя.
        var overReturnId = await host.CreateDraftAsync(
            DocumentType.Capitalization, WmsTestHost.D(4), host.WarehouseMain,
            WmsTestHost.L(host.ProductOne, 2m, price: 0m, lotId: lotId, returnToOriginalLot: true));
        var overReturn = await host.Posting.PostAsync(DocumentType.Capitalization, overReturnId);
        Assert.False(overReturn.IsSuccess);
        Assert.Contains("можно вернуть не более 1", overReturn.Error);

        Assert.Empty(await host.MovementsAsync(DocumentType.Capitalization, overReturnId));
        balance = Assert.Single(await host.BalancesAsync(host.ProductOne));
        Assert.Equal(9m, balance.Quantity);

        // Ровно остаток ёмкости возврата (1 шт.) провести можно.
        var exactId = await host.CreateDraftAsync(
            DocumentType.Capitalization, WmsTestHost.D(4), host.WarehouseMain,
            WmsTestHost.L(host.ProductOne, 1m, price: 0m, lotId: lotId, returnToOriginalLot: true));
        var exact = await host.Posting.PostAsync(DocumentType.Capitalization, exactId);
        Assert.True(exact.IsSuccess, exact.Error);
        balance = Assert.Single(await host.BalancesAsync(host.ProductOne));
        Assert.Equal(10m, balance.Quantity);
        Assert.Equal(0m, balance.ReturnCapacity);
    }

    [Fact]
    public async Task Capitalization_ReturnToLot_ValidatesLotPresence_Product_And_Warehouse()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        await host.ReceiptAsync(WmsTestHost.D(1), WmsTestHost.L(host.ProductOne, 10m, 100m));
        var lotId = Assert.Single(await host.BalancesAsync(host.ProductOne)).Lot.Id;

        async Task<Wms.Application.Common.Result<int>> SaveCapAsync(int warehouseId, DocumentLineInput line)
        {
            return await host.Documents.SaveDraftAsync(DocumentType.Capitalization, null, new DocumentInput
            {
                DocDate = WmsTestHost.D(2),
                WarehouseId = warehouseId,
                Lines = { line }
            });
        }

        var noLot = await SaveCapAsync(host.WarehouseMain,
            WmsTestHost.L(host.ProductOne, 1m, lotId: null, returnToOriginalLot: true));
        Assert.False(noLot.IsSuccess);
        Assert.Contains("выберите партию", noLot.Error, StringComparison.OrdinalIgnoreCase);

        var wrongProduct = await SaveCapAsync(host.WarehouseMain,
            WmsTestHost.L(host.ProductTwo, 1m, lotId: lotId, returnToOriginalLot: true));
        Assert.False(wrongProduct.IsSuccess);
        Assert.Contains("другому товару", wrongProduct.Error);

        var wrongWarehouse = await SaveCapAsync(host.WarehouseFbo,
            WmsTestHost.L(host.ProductOne, 1m, lotId: lotId, returnToOriginalLot: true));
        Assert.False(wrongWarehouse.IsSuccess);
        Assert.Contains("другом складе", wrongWarehouse.Error);

        // Возврат в партию без списаний из неё невозможен.
        var nothingConsumed = await SaveCapAsync(host.WarehouseMain,
            WmsTestHost.L(host.ProductOne, 1m, lotId: lotId, returnToOriginalLot: true));
        Assert.True(nothingConsumed.IsSuccess, nothingConsumed.Error);
        var post = await host.Posting.PostAsync(DocumentType.Capitalization, nothingConsumed.Value);
        Assert.False(post.IsSuccess);
        Assert.Contains("можно вернуть не более 0", post.Error);
    }

    [Fact]
    public async Task Capitalization_CanMixNewLot_And_ReturnToOriginalLot_InOneDocument()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        await host.ReceiptAsync(WmsTestHost.D(1), WmsTestHost.L(host.ProductOne, 10m, 100m));
        await host.SaleAsync(WmsTestHost.D(2), WmsTestHost.L(host.ProductOne, 3m, 200m));
        var lotId = Assert.Single(await host.BalancesAsync(host.ProductOne)).Lot.Id;

        var capId = await host.CapitalizationAsync(
            WmsTestHost.D(3),
            WmsTestHost.L(host.ProductOne, 2m, lotId: lotId, returnToOriginalLot: true),
            WmsTestHost.L(host.ProductOne, 4m, 130m));

        var lots = (await host.BalancesAsync(host.ProductOne)).OrderBy(b => b.Lot.Id).ToList();
        Assert.Equal(2, lots.Count);
        Assert.Equal(9m, lots[0].Quantity);   // 10 - 3 + 2
        Assert.Equal(900m, lots[0].Amount);
        Assert.Equal(4m, lots[1].Quantity);
        Assert.Equal(520m, lots[1].Amount);
        Assert.Equal(130m, lots[1].Lot.UnitCost);

        var capDetails = await host.Queries.GetDetailsAsync(DocumentType.Capitalization, capId);
        Assert.NotNull(capDetails);
        Assert.Equal(2, capDetails.Lines.Count);
        Assert.Equal(200m, capDetails.Lines[0].Amount);
        Assert.Equal(520m, capDetails.Lines[1].Amount);
        Assert.Equal(720m, capDetails.TotalAmount);

        var capMovements = await host.MovementsAsync(DocumentType.Capitalization, capId);
        Assert.Equal(2, capMovements.Count);
        Assert.All(capMovements, m => Assert.Equal(host.ProductOne, m.ProductId));
    }
}
