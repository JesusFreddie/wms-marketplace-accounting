using Wms.Application.Models;
using Wms.Domain.Entities;
using Wms.Domain.Enums;
using Wms.Infrastructure.Persistence;

namespace Wms.Tests;

public class TransitTests
{
    private static async Task<int> SaveTransitDraftAsync(
        WmsTestHost host,
        DateOnly docDate,
        int warehouseId,
        DateOnly expectedDeliveryDate,
        params DocumentLineInput[] lines)
    {
        var result = await host.Documents.SaveDraftAsync(DocumentType.Receipt, null, new DocumentInput
        {
            DocDate = docDate,
            WarehouseId = warehouseId,
            Kind = ReceiptKind.InTransit,
            ExpectedDeliveryDate = expectedDeliveryDate,
            Lines = lines.ToList()
        });
        Assert.True(result.IsSuccess, result.Error);
        return result.Value;
    }

    private static async Task<int> PostTransitReceiptAsync(
        WmsTestHost host,
        DateOnly docDate,
        int warehouseId,
        DateOnly expectedDeliveryDate,
        params DocumentLineInput[] lines)
    {
        var id = await SaveTransitDraftAsync(host, docDate, warehouseId, expectedDeliveryDate, lines);
        var post = await host.Posting.PostAsync(DocumentType.Receipt, id);
        Assert.True(post.IsSuccess, post.Error);
        return id;
    }

    private static async Task<List<TransitItem>> TransitItemsAsync(WmsTestHost host, int receiptId)
    {
        await using var uow = host.UowFactory.Create();
        return await uow.TransitItems.ListByReceiptAsync(receiptId);
    }

    [Fact]
    public async Task PostingInTransitReceipt_DoesNotChangeStockOrMovements_AndCreatesTransitItems()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        await host.ReceiptAsync(WmsTestHost.D(1), WmsTestHost.L(host.ProductOne, 10m, 100m));
        var beforeBalances = await host.BalancesAsync(host.ProductOne);
        var beforeMovements = await host.MovementsAsync();

        var receiptId = await PostTransitReceiptAsync(
            host, WmsTestHost.D(2), host.WarehouseMain, WmsTestHost.D(6),
            WmsTestHost.L(host.ProductOne, 5m, 200m, factor: 2m));

        // Остатки, себестоимость и регистр движений не изменились.
        var afterBalances = await host.BalancesAsync(host.ProductOne);
        Assert.Equal(beforeBalances.Count, afterBalances.Count);
        Assert.Equal(beforeBalances.Sum(b => b.Quantity), afterBalances.Sum(b => b.Quantity));
        Assert.Equal(beforeBalances.Sum(b => b.Amount), afterBalances.Sum(b => b.Amount));
        Assert.Equal(beforeMovements.Count, (await host.MovementsAsync()).Count);
        Assert.Empty(await host.MovementsAsync(DocumentType.Receipt, receiptId));

        // Строка в пути создана в количестве единиц хранения (5 × 2 = 10).
        var item = Assert.Single(await TransitItemsAsync(host, receiptId));
        Assert.Equal(receiptId, item.ReceiptId);
        Assert.Equal(host.ProductOne, item.ProductId);
        Assert.Equal(host.WarehouseMain, item.WarehouseId);
        Assert.Equal(WmsTestHost.D(2), item.DocDate);
        Assert.Equal(WmsTestHost.D(6), item.ExpectedDeliveryDate);
        Assert.Equal(10m, item.Quantity);
        Assert.Equal(host.UnitSh, item.UnitId);
        Assert.Equal(200m, item.Price);
        Assert.Equal(2000m, item.Amount);
        Assert.Equal(TransitStatus.InTransit, item.Status);

        var details = await host.Queries.GetDetailsAsync(DocumentType.Receipt, receiptId);
        Assert.NotNull(details);
        Assert.Equal(ReceiptKind.InTransit, details.ReceiptKind);
        Assert.Equal(WmsTestHost.D(6), details.ExpectedDeliveryDate);
        Assert.Empty(details.Movements);
        Assert.Single(details.TransitItems);
    }

    [Fact]
    public async Task ArrivingTransitReceipt_CreatesLotAndReceiptMovement_AndFifoUsesItsPrice()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        var receiptId = await PostTransitReceiptAsync(
            host, WmsTestHost.D(1), host.WarehouseMain, WmsTestHost.D(5),
            WmsTestHost.L(host.ProductOne, 10m, 100m));

        // До оприходования остатка нет.
        Assert.Empty(await host.BalancesAsync(host.ProductOne));

        var arrive = await host.Posting.ArriveReceiptAsync(receiptId, WmsTestHost.D(3));
        Assert.True(arrive.IsSuccess, arrive.Error);

        var balance = Assert.Single(await host.BalancesAsync(host.ProductOne));
        Assert.Equal(10m, balance.Quantity);
        Assert.Equal(1000m, balance.Amount);
        Assert.Equal(100m, balance.Lot.UnitCost);
        Assert.Equal(WmsTestHost.D(3), balance.Lot.DocDate);

        var movement = Assert.Single(await host.MovementsAsync(DocumentType.Receipt, receiptId));
        Assert.Equal(balance.Lot.Id, movement.LotId);
        Assert.Equal(WmsTestHost.D(3), movement.DocDate);
        Assert.Equal(10m, movement.Quantity);
        Assert.Equal(1000m, movement.Amount);

        var item = Assert.Single(await TransitItemsAsync(host, receiptId));
        Assert.Equal(TransitStatus.Arrived, item.Status);
        Assert.NotNull(item.ArrivedAt);

        var details = await host.Queries.GetDetailsAsync(DocumentType.Receipt, receiptId);
        Assert.NotNull(details);
        Assert.Equal(WmsTestHost.D(3), details.ArrivedAt);
        Assert.Equal(ReceiptKind.InTransit, details.ReceiptKind);

        // Продажа списывает новую партию по цене строки прихода в пути.
        var saleId = await host.SaleAsync(WmsTestHost.D(4), WmsTestHost.L(host.ProductOne, 4m, 300m));
        var saleMovement = Assert.Single(await host.MovementsAsync(DocumentType.Sale, saleId));
        Assert.Equal(-400m, saleMovement.Amount);
        Assert.Equal(100m, Assert.Single(saleMovement.Consumptions).UnitCost);
        Assert.Equal(6m, Assert.Single(await host.BalancesAsync(host.ProductOne)).Quantity);
    }

    [Fact]
    public async Task ArrivingTransitItem_CreatesOnlyThatLine_AndDocumentArrivalCompletesTheRest()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        var receiptId = await PostTransitReceiptAsync(
            host, WmsTestHost.D(1), host.WarehouseMain, WmsTestHost.D(5),
            WmsTestHost.L(host.ProductOne, 10m, 100m),
            WmsTestHost.L(host.ProductTwo, 4m, 250m));

        var items = await TransitItemsAsync(host, receiptId);
        var first = items.Single(i => i.ProductId == host.ProductOne);
        var second = items.Single(i => i.ProductId == host.ProductTwo);

        var itemArrive = await host.Posting.ArriveTransitItemAsync(first.Id, WmsTestHost.D(2));
        Assert.True(itemArrive.IsSuccess, itemArrive.Error);

        Assert.Equal(10m, Assert.Single(await host.BalancesAsync(host.ProductOne)).Quantity);
        Assert.Empty(await host.BalancesAsync(host.ProductTwo));
        Assert.Equal(TransitStatus.Arrived, (await TransitItemsAsync(host, receiptId)).Single(i => i.Id == first.Id).Status);
        Assert.Equal(TransitStatus.InTransit, (await TransitItemsAsync(host, receiptId)).Single(i => i.Id == second.Id).Status);

        var restArrive = await host.Posting.ArriveReceiptAsync(receiptId, WmsTestHost.D(4));
        Assert.True(restArrive.IsSuccess, restArrive.Error);

        Assert.Equal(4m, Assert.Single(await host.BalancesAsync(host.ProductTwo)).Quantity);
        Assert.Equal(2, (await host.MovementsAsync(DocumentType.Receipt, receiptId)).Count);
    }

    [Fact]
    public async Task RepeatedArrival_DoesNotCreateDuplicates()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        var receiptId = await PostTransitReceiptAsync(
            host, WmsTestHost.D(1), host.WarehouseMain, WmsTestHost.D(5),
            WmsTestHost.L(host.ProductOne, 10m, 100m));
        var item = Assert.Single(await TransitItemsAsync(host, receiptId));

        var first = await host.Posting.ArriveReceiptAsync(receiptId, WmsTestHost.D(2));
        Assert.True(first.IsSuccess, first.Error);

        var lotsBefore = await host.BalancesAsync(host.ProductOne);
        var movementsBefore = await host.MovementsAsync(DocumentType.Receipt, receiptId);

        var second = await host.Posting.ArriveReceiptAsync(receiptId, WmsTestHost.D(2));
        Assert.False(second.IsSuccess);
        Assert.Contains("оприходован", second.Error, StringComparison.OrdinalIgnoreCase);

        var third = await host.Posting.ArriveTransitItemAsync(item.Id, WmsTestHost.D(2));
        Assert.False(third.IsSuccess);

        Assert.Equal(lotsBefore.Sum(b => b.Quantity), (await host.BalancesAsync(host.ProductOne)).Sum(b => b.Quantity));
        Assert.Equal(movementsBefore.Count, (await host.MovementsAsync(DocumentType.Receipt, receiptId)).Count);
        Assert.Single(await host.BalancesAsync(host.ProductOne));
        Assert.Single(await host.MovementsAsync(DocumentType.Receipt, receiptId));
    }

    [Fact]
    public async Task ReversingPostedInTransitReceipt_CancelsItems_AndDoesNotChangeStock()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        await host.ReceiptAsync(WmsTestHost.D(1), WmsTestHost.L(host.ProductOne, 7m, 90m));
        var before = await host.BalancesAsync(host.ProductOne);

        var receiptId = await PostTransitReceiptAsync(
            host, WmsTestHost.D(2), host.WarehouseMain, WmsTestHost.D(6),
            WmsTestHost.L(host.ProductOne, 5m, 200m));

        var reverse = await host.Posting.ReverseAsync(DocumentType.Receipt, receiptId);
        Assert.True(reverse.IsSuccess, reverse.Error);

        var item = Assert.Single(await TransitItemsAsync(host, receiptId));
        Assert.Equal(TransitStatus.Cancelled, item.Status);
        Assert.Empty(await host.MovementsAsync(DocumentType.Receipt, receiptId));

        var after = await host.BalancesAsync(host.ProductOne);
        Assert.Equal(before.Sum(b => b.Quantity), after.Sum(b => b.Quantity));
        Assert.Equal(before.Sum(b => b.Amount), after.Sum(b => b.Amount));

        // Строки документа и сам документ сохранены, документ помечен сторнированным.
        var details = await host.Queries.GetDetailsAsync(DocumentType.Receipt, receiptId);
        Assert.NotNull(details);
        Assert.True(details.IsReversed);
        Assert.Single(details.Lines);
        Assert.Single(details.TransitItems);

        // Отменённый документ не показывается на странице «В пути».
        var page = await host.Transit.GetPageAsync();
        Assert.Equal(0, page.ProductsCount);
        Assert.Empty(page.Rows);
    }

    [Fact]
    public async Task TransitPage_AggregatesByProductAndUnit_WithoutMixingUnits()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        await PostTransitReceiptAsync(
            host, WmsTestHost.D(1), host.WarehouseMain, WmsTestHost.D(20),
            WmsTestHost.L(host.ProductOne, 10m, 100m),
            WmsTestHost.L(host.ProductTwo, 2.5m, 200m));
        await PostTransitReceiptAsync(
            host, WmsTestHost.D(2), host.WarehouseFbo, WmsTestHost.D(22),
            WmsTestHost.L(host.ProductOne, 5m, 120m));

        await using (var uow = host.UowFactory.Create())
        {
            var all = await uow.TransitItems.ListAsync(TransitStatus.InTransit);
            Assert.Equal(3, all.Count);
        }

        var page = await host.Transit.GetPageAsync();

        Assert.Equal(2, page.ProductsCount);
        Assert.Equal(2100m, page.TotalAmount);
        Assert.Equal(WmsTestHost.D(20), page.NearestExpectedDeliveryDate);
        Assert.Equal(0, page.OverdueCount);

        var productOne = page.Rows.Single(r => r.ProductId == host.ProductOne);
        Assert.Equal(1600m, productOne.Amount);
        Assert.Equal(15m, Assert.Single(productOne.QuantityByUnit).Quantity);
        Assert.Equal("шт", productOne.QuantityByUnit[0].ShortName);
        Assert.Equal(2, productOne.DocumentsCount);
        Assert.Equal(2, productOne.WarehouseNames.Count);
        Assert.Contains("Основной склад", productOne.WarehouseNames);
        Assert.Contains("ФБО склад", productOne.WarehouseNames);
        Assert.Equal(WmsTestHost.D(20), productOne.NearestExpectedDeliveryDate);

        var productTwo = page.Rows.Single(r => r.ProductId == host.ProductTwo);
        Assert.Equal(500m, productTwo.Amount);
        Assert.Equal(2.5m, Assert.Single(productTwo.QuantityByUnit).Quantity);
        Assert.Equal("кг", productTwo.QuantityByUnit[0].ShortName);

        // Итог по единицам не смешивает штуки и килограммы.
        Assert.Equal(2, page.QuantityByUnit.Count);
        Assert.Equal(15m, page.QuantityByUnit.Single(q => q.ShortName == "шт").Quantity);
        Assert.Equal(2.5m, page.QuantityByUnit.Single(q => q.ShortName == "кг").Quantity);
        Assert.Equal(page.TotalAmount, page.Rows.Sum(r => r.Amount));

        // Боковая панель товара видит оба документа.
        var details = await host.Transit.GetProductDetailsAsync(host.ProductOne);
        Assert.NotNull(details);
        Assert.Equal(1600m, details.TotalAmount);
        Assert.Equal(15m, Assert.Single(details.QuantityByUnit).Quantity);
        Assert.Equal(2, details.Documents.Count);
        Assert.All(details.Documents, d => Assert.Equal(TransitStatus.InTransit, d.Status));
        Assert.Equal(2, details.Documents.Select(d => d.ReceiptId).Distinct().Count());
    }

    [Fact]
    public async Task OverdueFlag_AppliesOnlyToInTransitItemsWithPastExpectedDate()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        // Сегодня в тестовом окружении 15.01.2026; дата поставки 05.01 — в прошлом.
        var receiptId = await PostTransitReceiptAsync(
            host, WmsTestHost.D(1), host.WarehouseMain, WmsTestHost.D(5),
            WmsTestHost.L(host.ProductOne, 10m, 100m));

        var page = await host.Transit.GetPageAsync();
        var row = Assert.Single(page.Rows);
        Assert.True(row.IsOverdue);
        Assert.Equal(1, page.OverdueCount);

        var details = await host.Transit.GetProductDetailsAsync(host.ProductOne);
        Assert.NotNull(details);
        Assert.True(details.IsOverdue);
        Assert.True(Assert.Single(details.Documents).IsOverdue);

        var arrive = await host.Posting.ArriveReceiptAsync(receiptId, WmsTestHost.D(6));
        Assert.True(arrive.IsSuccess, arrive.Error);

        // Прибывшая строка не считается просроченной и не показывается в активной таблице.
        page = await host.Transit.GetPageAsync();
        Assert.Empty(page.Rows);
        Assert.Equal(0, page.OverdueCount);

        details = await host.Transit.GetProductDetailsAsync(host.ProductOne);
        Assert.NotNull(details);
        var arrivedRow = Assert.Single(details.Documents);
        Assert.Equal(TransitStatus.Arrived, arrivedRow.Status);
        Assert.False(arrivedRow.IsOverdue);
    }

    [Fact]
    public async Task InTransitReceipt_ValidatesExpectedDeliveryDate_AndDraftKindCanBeSwitched()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        var missing = await host.Documents.SaveDraftAsync(DocumentType.Receipt, null, new DocumentInput
        {
            DocDate = WmsTestHost.D(5),
            WarehouseId = host.WarehouseMain,
            Kind = ReceiptKind.InTransit,
            Lines = { WmsTestHost.L(host.ProductOne, 1m, 100m) }
        });
        Assert.False(missing.IsSuccess);

        var earlier = await host.Documents.SaveDraftAsync(DocumentType.Receipt, null, new DocumentInput
        {
            DocDate = WmsTestHost.D(5),
            WarehouseId = host.WarehouseMain,
            Kind = ReceiptKind.InTransit,
            ExpectedDeliveryDate = WmsTestHost.D(4),
            Lines = { WmsTestHost.L(host.ProductOne, 1m, 100m) }
        });
        Assert.False(earlier.IsSuccess);

        var draftId = await SaveTransitDraftAsync(
            host, WmsTestHost.D(5), host.WarehouseMain, WmsTestHost.D(8),
            WmsTestHost.L(host.ProductOne, 1m, 100m));

        // Переключение черновика на обычный приход скрывает и очищает дату поставки.
        var switched = await host.Documents.SaveDraftAsync(DocumentType.Receipt, draftId, new DocumentInput
        {
            DocDate = WmsTestHost.D(5),
            WarehouseId = host.WarehouseMain,
            Kind = ReceiptKind.Regular,
            ExpectedDeliveryDate = WmsTestHost.D(8),
            Lines = { WmsTestHost.L(host.ProductOne, 1m, 100m) }
        });
        Assert.True(switched.IsSuccess, switched.Error);

        var draft = await host.Documents.GetDraftAsync(DocumentType.Receipt, draftId);
        Assert.True(draft.IsSuccess, draft.Error);
        Assert.Equal(ReceiptKind.Regular, draft.Value!.Kind);
        Assert.Null(draft.Value.ExpectedDeliveryDate);

        // После проведения тип изменить нельзя: документ недоступен для редактирования.
        var post = await host.Posting.PostAsync(DocumentType.Receipt, draftId);
        Assert.True(post.IsSuccess, post.Error);
        var editPosted = await host.Documents.GetDraftAsync(DocumentType.Receipt, draftId);
        Assert.False(editPosted.IsSuccess);
    }
}

public class TransitSeedTests
{
    [Fact]
    public async Task DemoSeed_ContainsFutureAndOverdueTransitReceipts_WithoutMovements()
    {
        await using var host = new WmsTestHost();
        var seeder = new DemoDataSeeder(host.Catalog, host.Documents, host.Posting, host.UowFactory, host.Clock);
        await seeder.SeedAsync();

        await using var uow = host.UowFactory.Create();
        var transitReceipts = (await uow.Receipts.GetAllAsync())
            .Where(r => r.Kind == ReceiptKind.InTransit)
            .ToList();
        Assert.Equal(2, transitReceipts.Count);

        var today = DateOnly.FromDateTime(host.Clock.UtcNow.UtcDateTime);
        Assert.Contains(transitReceipts, r => r.ExpectedDeliveryDate < today);
        Assert.Contains(transitReceipts, r => r.ExpectedDeliveryDate >= today);

        var items = await uow.TransitItems.ListAsync(TransitStatus.InTransit);
        Assert.NotEmpty(items);

        var page = await host.Transit.GetPageAsync();
        Assert.True(page.OverdueCount > 0);
        Assert.NotEmpty(page.Rows);

        var receiptIds = transitReceipts.Select(r => r.Id).ToHashSet();
        var movements = await host.MovementsAsync();
        Assert.DoesNotContain(movements, m => m.DocType == DocumentType.Receipt && receiptIds.Contains(m.DocumentId));
    }
}
