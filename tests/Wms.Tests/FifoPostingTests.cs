using Wms.Application.Models;
using Wms.Domain.Entities;
using Wms.Domain.Enums;
using Wms.Domain.Rules;

namespace Wms.Tests;

public class FifoPostingTests
{
    [Fact]
    public async Task Receipt_Draft_DoesNotCreateMovements_And_Post_CreatesLotAndMovement()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        var draftId = await host.CreateDraftAsync(
            DocumentType.Receipt, WmsTestHost.D(1), host.WarehouseMain,
            WmsTestHost.L(host.ProductOne, 10m, 100m));

        Assert.Empty(await host.MovementsAsync());
        Assert.Empty(await host.BalancesAsync(host.ProductOne));

        var draft = await host.Queries.GetDetailsAsync(DocumentType.Receipt, draftId);
        Assert.NotNull(draft);
        Assert.Equal(DocumentStatus.Draft, draft.Status);
        Assert.Null(draft.PostedAt);
        Assert.Equal("REC-000001", draft.Number);
        Assert.Equal(1000m, draft.TotalAmount);

        var result = await host.Posting.PostAsync(DocumentType.Receipt, draftId);
        Assert.True(result.IsSuccess, result.Error);

        var posted = await host.Queries.GetDetailsAsync(DocumentType.Receipt, draftId);
        Assert.NotNull(posted);
        Assert.Equal(DocumentStatus.Posted, posted.Status);
        Assert.Equal(host.Clock.UtcNow, posted.PostedAt);
        Assert.Single(posted.Lines);
        Assert.NotNull(posted.Lines[0].LotId);
        Assert.Equal(1000m, posted.Lines[0].Amount);

        var lotId = posted.Lines[0].LotId!.Value;
        var balances = await host.BalancesAsync(host.ProductOne);
        var lot = Assert.Single(balances);
        Assert.Equal(lotId, lot.Lot.Id);
        Assert.Equal(100m, lot.Lot.UnitCost);
        Assert.Equal(10m, lot.Lot.InitialQuantity);
        Assert.Equal(WmsTestHost.D(1), lot.Lot.DocDate);
        Assert.Equal(posted.Lines[0].LineId, lot.Lot.ReceiptLineId);
        Assert.Equal(10m, lot.Quantity);
        Assert.Equal(1000m, lot.Amount);

        var movement = Assert.Single(await host.MovementsAsync(DocumentType.Receipt, draftId));
        Assert.Equal(lotId, movement.LotId);
        Assert.Equal(10m, movement.Quantity);
        Assert.Equal(1000m, movement.Amount);
        Assert.Equal(host.Clock.UtcNow, movement.CreatedAt);
        Assert.False(movement.IsReversal);

        var secondPost = await host.Posting.PostAsync(DocumentType.Receipt, draftId);
        Assert.False(secondPost.IsSuccess);
        Assert.Contains("черновик", secondPost.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Sale_UsesFifo_LotOrder_And_CreatesConsumptionBreakdown()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        var receipt1 = await host.ReceiptAsync(WmsTestHost.D(1), WmsTestHost.L(host.ProductOne, 10m, 100m));
        var receipt2 = await host.ReceiptAsync(WmsTestHost.D(5), WmsTestHost.L(host.ProductOne, 10m, 120m));
        var saleId = await host.SaleAsync(WmsTestHost.D(10), WmsTestHost.L(host.ProductOne, 15m, 200m));

        var saleMovements = await host.MovementsAsync(DocumentType.Sale, saleId);
        var movement = Assert.Single(saleMovements);
        Assert.Null(movement.LotId);
        Assert.Equal(-15m, movement.Quantity);
        Assert.Equal(-1600m, movement.Amount);

        Assert.Equal(2, movement.Consumptions.Count);
        var first = movement.Consumptions.OrderBy(c => c.Id).First();
        var second = movement.Consumptions.OrderBy(c => c.Id).Last();
        Assert.Equal(10m, first.Quantity);
        Assert.Equal(100m, first.UnitCost);
        Assert.Equal(1000m, first.Amount);
        Assert.Equal(5m, second.Quantity);
        Assert.Equal(120m, second.UnitCost);
        Assert.Equal(600m, second.Amount);

        var balances = (await host.BalancesAsync(host.ProductOne)).OrderBy(b => b.Lot.Id).ToList();
        Assert.Equal(2, balances.Count);
        Assert.Equal(0m, balances[0].Quantity);
        Assert.Equal(0m, balances[0].Amount);
        Assert.Equal(5m, balances[1].Quantity);
        Assert.Equal(600m, balances[1].Amount);
        Assert.Equal(10m, balances[0].NetConsumedQuantity);
        Assert.Equal(5m, balances[1].NetConsumedQuantity);

        var details = await host.Queries.GetDetailsAsync(DocumentType.Sale, saleId);
        Assert.NotNull(details);
        Assert.Equal(3000m, details.TotalAmount);
        Assert.Equal(2, details.Lines[0].Allocations.Count);
        Assert.All(details.Lines[0].Allocations, a => Assert.False(a.IsReversal));

        var dashboard = await host.DashboardAsync(WmsTestHost.D(1), WmsTestHost.D(15));
        Assert.Equal(3000m, dashboard.Revenue);
        Assert.Equal(1600m, dashboard.Cogs);
        Assert.Equal(1400m, dashboard.GrossProfit);
        Assert.Equal(1400m / 3000m * 100m, dashboard.MarginPercent);
    }

    [Fact]
    public async Task Sale_WithInsufficientStock_FailsAtomically_And_LeavesDraft()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        await host.ReceiptAsync(WmsTestHost.D(1), WmsTestHost.L(host.ProductOne, 5m, 100m));

        // Первая строка покрывается остатком, вторая — нет: проведение должно откатиться целиком.
        var saleId = await host.CreateDraftAsync(
            DocumentType.Sale, WmsTestHost.D(2), host.WarehouseMain,
            WmsTestHost.L(host.ProductOne, 3m, 200m),
            WmsTestHost.L(host.ProductOne, 5m, 200m));

        var result = await host.Posting.PostAsync(DocumentType.Sale, saleId);
        Assert.False(result.IsSuccess);
        Assert.Contains("недостаточно", result.Error, StringComparison.OrdinalIgnoreCase);

        Assert.Empty(await host.MovementsAsync(DocumentType.Sale));
        var balance = Assert.Single(await host.BalancesAsync(host.ProductOne));
        Assert.Equal(5m, balance.Quantity);
        Assert.Equal(500m, balance.Amount);

        var details = await host.Queries.GetDetailsAsync(DocumentType.Sale, saleId);
        Assert.NotNull(details);
        Assert.Equal(DocumentStatus.Draft, details.Status);
        Assert.Empty(details.Movements);
    }

    [Fact]
    public async Task Sale_MultipleLines_OfSameProduct_ShareAvailableStock()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        await host.ReceiptAsync(WmsTestHost.D(1), WmsTestHost.L(host.ProductOne, 10m, 100m));
        var saleId = await host.SaleAsync(
            WmsTestHost.D(2),
            WmsTestHost.L(host.ProductOne, 6m, 200m),
            WmsTestHost.L(host.ProductOne, 4m, 210m));

        var movements = await host.MovementsAsync(DocumentType.Sale, saleId);
        Assert.Equal(2, movements.Count);
        Assert.All(movements, m => Assert.Equal(host.ProductOne, m.ProductId));
        var balance = Assert.Single(await host.BalancesAsync(host.ProductOne));
        Assert.Equal(0m, balance.Quantity);
        Assert.Equal(10m, balance.NetConsumedQuantity);

        var dashboard = await host.DashboardAsync(WmsTestHost.D(1), WmsTestHost.D(3));
        Assert.Equal(6m * 200m + 4m * 210m, dashboard.Revenue);
        Assert.Equal(1000m, dashboard.Cogs);
    }

    [Fact]
    public async Task QuantityRules_RespectFractionalUnits_Scale_AndPositiveValues()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        async Task<Wms.Application.Common.Result<int>> SaveReceiptAsync(DocumentLineInput line)
        {
            var input = new DocumentInput
            {
                DocDate = WmsTestHost.D(1),
                WarehouseId = host.WarehouseMain,
                Lines = { line }
            };
            return await host.Documents.SaveDraftAsync(DocumentType.Receipt, null, input);
        }

        // Штучный товар: дробное количество запрещено.
        var fractionalPiece = await SaveReceiptAsync(WmsTestHost.L(host.ProductOne, 1.5m, 100m));
        Assert.False(fractionalPiece.IsSuccess);
        Assert.Contains("дробное", fractionalPiece.Error, StringComparison.OrdinalIgnoreCase);

        // Весовой товар: дробное количество разрешено, точность — до 3 знаков.
        var fractionalKg = await SaveReceiptAsync(WmsTestHost.L(host.ProductTwo, 1.5m, 100m));
        Assert.True(fractionalKg.IsSuccess, fractionalKg.Error);

        var tooPrecise = await SaveReceiptAsync(WmsTestHost.L(host.ProductTwo, 1.2345m, 100m));
        Assert.False(tooPrecise.IsSuccess);
        Assert.Contains("3 знаков", tooPrecise.Error);

        var zero = await SaveReceiptAsync(WmsTestHost.L(host.ProductOne, 0m, 100m));
        Assert.False(zero.IsSuccess);
        Assert.Contains("больше нуля", zero.Error);

        var negativePrice = await SaveReceiptAsync(WmsTestHost.L(host.ProductOne, 1m, -1m));
        Assert.False(negativePrice.IsSuccess);
        Assert.Contains("Цена", negativePrice.Error);

        var zeroFactor = await SaveReceiptAsync(WmsTestHost.L(host.ProductOne, 1m, 100m, factor: 0m));
        Assert.False(zeroFactor.IsSuccess);
        Assert.Contains("Коэффициент", zeroFactor.Error);

        var posted = await host.Posting.PostAsync(DocumentType.Receipt, fractionalKg.Value);
        Assert.True(posted.IsSuccess, posted.Error);
        var balance = Assert.Single(await host.BalancesAsync(host.ProductTwo));
        Assert.Equal(1.5m, balance.Quantity);
    }

    [Fact]
    public async Task ConversionFactor_ConvertsQuantityToStorageUnits()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        // 2 упаковки по 10 кг = 20 кг хранения; цена 50 ₽ за кг хранения.
        var receiptId = await host.ReceiptAsync(
            WmsTestHost.D(1),
            WmsTestHost.L(host.ProductOne, 2m, 50m, factor: 10m));

        var balance = Assert.Single(await host.BalancesAsync(host.ProductOne));
        Assert.Equal(20m, balance.Lot.InitialQuantity);
        Assert.Equal(50m, balance.Lot.UnitCost);
        Assert.Equal(20m, balance.Quantity);
        Assert.Equal(1000m, balance.Amount);

        var receiptDetails = await host.Queries.GetDetailsAsync(DocumentType.Receipt, receiptId);
        Assert.NotNull(receiptDetails);
        Assert.Equal(2m, receiptDetails.Lines[0].Quantity);
        Assert.Equal(10m, receiptDetails.Lines[0].ConversionFactor);
        Assert.Equal(1000m, receiptDetails.Lines[0].Amount);

        // Продажа 1 единицы (10 кг хранения) по 900 ₽ за единицу: выручка 900, себестоимость 500.
        var saleId = await host.SaleAsync(
            WmsTestHost.D(2),
            WmsTestHost.L(host.ProductOne, 1m, 900m, factor: 10m));

        var saleMovement = Assert.Single(await host.MovementsAsync(DocumentType.Sale, saleId));
        Assert.Equal(-10m, saleMovement.Quantity);
        Assert.Equal(-500m, saleMovement.Amount);

        var saleDetails = await host.Queries.GetDetailsAsync(DocumentType.Sale, saleId);
        Assert.NotNull(saleDetails);
        Assert.Equal(900m, saleDetails.Lines[0].Amount);

        balance = Assert.Single(await host.BalancesAsync(host.ProductOne));
        Assert.Equal(10m, balance.Quantity);
        Assert.Equal(500m, balance.Amount);

        var dashboard = await host.DashboardAsync(WmsTestHost.D(1), WmsTestHost.D(3));
        Assert.Equal(900m, dashboard.Revenue);
        Assert.Equal(500m, dashboard.Cogs);
        Assert.Equal(400m, dashboard.GrossProfit);
    }

    [Fact]
    public async Task Sale_ExternalOrder_IsIdempotentPair_And_NullablePairsAllowed()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();
        await host.ReceiptAsync(WmsTestHost.D(1), WmsTestHost.L(host.ProductOne, 100m, 100m));

        await host.SaleAsync(
            WmsTestHost.D(2),
            WmsTestHost.L(host.ProductOne, 1m, 200m, marketplace: Marketplace.Ozon, externalOrderId: "ORD-1"));

        async Task<Wms.Application.Common.Result<int>> SaveSaleAsync(params DocumentLineInput[] lines)
        {
            return await host.Documents.SaveDraftAsync(DocumentType.Sale, null, new DocumentInput
            {
                DocDate = WmsTestHost.D(3),
                WarehouseId = host.WarehouseMain,
                Lines = lines.ToList()
            });
        }

        var duplicate = await SaveSaleAsync(
            WmsTestHost.L(host.ProductOne, 1m, 200m, marketplace: Marketplace.Ozon, externalOrderId: "ORD-1"));
        Assert.False(duplicate.IsSuccess);
        Assert.Contains("уже зарегистрирован", duplicate.Error);

        var duplicateWithSpaces = await SaveSaleAsync(
            WmsTestHost.L(host.ProductOne, 1m, 200m, marketplace: Marketplace.Ozon, externalOrderId: "  ORD-1  "));
        Assert.False(duplicateWithSpaces.IsSuccess);

        // Тот же номер заказа на другой площадке допустим.
        var otherMarketplace = await SaveSaleAsync(
            WmsTestHost.L(host.ProductOne, 1m, 200m, marketplace: Marketplace.Wildberries, externalOrderId: "ORD-1"));
        Assert.True(otherMarketplace.IsSuccess, otherMarketplace.Error);

        // Без площадки и заказа можно сохранять сколько угодно строк.
        var withoutExternal1 = await SaveSaleAsync(WmsTestHost.L(host.ProductOne, 1m, 200m));
        var withoutExternal2 = await SaveSaleAsync(WmsTestHost.L(host.ProductOne, 1m, 200m));
        Assert.True(withoutExternal1.IsSuccess, withoutExternal1.Error);
        Assert.True(withoutExternal2.IsSuccess, withoutExternal2.Error);

        // Пара задаётся только вместе.
        var onlyMarketplace = await SaveSaleAsync(
            WmsTestHost.L(host.ProductOne, 1m, 200m, marketplace: Marketplace.Ozon));
        Assert.False(onlyMarketplace.IsSuccess);
        Assert.Contains("внешний номер", onlyMarketplace.Error, StringComparison.OrdinalIgnoreCase);

        var onlyOrder = await SaveSaleAsync(
            WmsTestHost.L(host.ProductOne, 1m, 200m, externalOrderId: "ORD-2"));
        Assert.False(onlyOrder.IsSuccess);
        Assert.Contains("площадку", onlyOrder.Error, StringComparison.OrdinalIgnoreCase);

        var duplicateInOneDocument = await SaveSaleAsync(
            WmsTestHost.L(host.ProductOne, 1m, 200m, marketplace: Marketplace.Other, externalOrderId: "ORD-3"),
            WmsTestHost.L(host.ProductOne, 1m, 200m, marketplace: Marketplace.Other, externalOrderId: "ORD-3"));
        Assert.False(duplicateInOneDocument.IsSuccess);
        Assert.Contains("более одного раза", duplicateInOneDocument.Error);

    }

    [Fact]
    public async Task WriteOff_And_Issue_UseFifo_And_WriteOffKeepsReason()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        await host.ReceiptAsync(WmsTestHost.D(1), WmsTestHost.L(host.ProductOne, 10m, 100m));
        await host.ReceiptAsync(WmsTestHost.D(2), WmsTestHost.L(host.ProductOne, 10m, 150m));

        var writeOffInput = new DocumentInput
        {
            DocDate = WmsTestHost.D(3),
            WarehouseId = host.WarehouseMain,
            Comment = "Порча",
            WriteOffReason = WriteOffReason.Spoilage,
            Lines = { WmsTestHost.L(host.ProductOne, 12m) }
        };
        var save = await host.Documents.SaveDraftAsync(DocumentType.WriteOff, null, writeOffInput);
        Assert.True(save.IsSuccess, save.Error);
        var writeOffId = save.Value;

        // Черновик списания не влияет на регистр.
        Assert.Empty(await host.MovementsAsync(DocumentType.WriteOff));

        var post = await host.Posting.PostAsync(DocumentType.WriteOff, writeOffId);
        Assert.True(post.IsSuccess, post.Error);

        var writeOffMovement = Assert.Single(await host.MovementsAsync(DocumentType.WriteOff, writeOffId));
        Assert.Equal(-12m, writeOffMovement.Quantity);
        Assert.Equal(-1300m, writeOffMovement.Amount);
        Assert.Equal(2, writeOffMovement.Consumptions.Count);

        var details = await host.Queries.GetDetailsAsync(DocumentType.WriteOff, writeOffId);
        Assert.NotNull(details);
        Assert.Equal(WriteOffReason.Spoilage, details.WriteOffReason);
        Assert.Equal(1300m, details.TotalAmount);

        var issueId = await host.IssueAsync(WmsTestHost.D(4), WmsTestHost.L(host.ProductOne, 3m));
        var issueMovement = Assert.Single(await host.MovementsAsync(DocumentType.Issue, issueId));
        Assert.Equal(-3m, issueMovement.Quantity);
        Assert.Equal(-450m, issueMovement.Amount);

        var issueDetails = await host.Queries.GetDetailsAsync(DocumentType.Issue, issueId);
        Assert.NotNull(issueDetails);
        Assert.Equal(450m, issueDetails.TotalAmount);

        var balances = (await host.BalancesAsync(host.ProductOne)).OrderBy(b => b.Lot.Id).ToList();
        Assert.Equal(2, balances.Count);
        Assert.Equal(0m, balances[0].Quantity);
        Assert.Equal(5m, balances[1].Quantity);
        Assert.Equal(750m, balances[1].Amount);
        Assert.Equal(5m, balances.Sum(b => b.Quantity));
        Assert.Equal(750m, balances.Sum(b => b.Amount));

        var dashboard = await host.DashboardAsync(WmsTestHost.D(1), WmsTestHost.D(5));
        Assert.Equal(1300m, dashboard.WriteOffCost);
        Assert.Equal(450m, dashboard.IssueCost);
        Assert.Equal(0m, dashboard.Revenue);
        Assert.Equal(0m, dashboard.Cogs);
    }

    [Fact]
    public async Task OutgoingLine_WithSpecificLot_ConsumesOnlyThatLot_AndValidatesOwnership()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        await host.ReceiptAsync(WmsTestHost.D(1), WmsTestHost.L(host.ProductOne, 10m, 100m));
        await host.ReceiptAsync(WmsTestHost.D(2), WmsTestHost.L(host.ProductOne, 10m, 200m));
        var lots = (await host.BalancesAsync(host.ProductOne)).OrderBy(b => b.Lot.Id).ToList();
        var lot1 = lots[0].Lot.Id;
        var lot2 = lots[1].Lot.Id;

        var saleId = await host.SaleAsync(
            WmsTestHost.D(3),
            WmsTestHost.L(host.ProductOne, 3m, 300m, lotId: lot2));

        var movement = Assert.Single(await host.MovementsAsync(DocumentType.Sale, saleId));
        Assert.Equal(-3m, movement.Quantity);
        Assert.Equal(-600m, movement.Amount);
        var consumption = Assert.Single(movement.Consumptions);
        Assert.Equal(lot2, consumption.LotId);

        lots = (await host.BalancesAsync(host.ProductOne)).OrderBy(b => b.Lot.Id).ToList();
        Assert.Equal(10m, lots[0].Quantity);
        Assert.Equal(7m, lots[1].Quantity);

        // В указанной партии недостаточно товара — проведение отклоняется.
        var secondSaleId = await host.CreateDraftAsync(
            DocumentType.Sale, WmsTestHost.D(4), host.WarehouseMain,
            WmsTestHost.L(host.ProductOne, 8m, 300m, lotId: lot2));
        var post = await host.Posting.PostAsync(DocumentType.Sale, secondSaleId);
        Assert.False(post.IsSuccess);
        Assert.Contains($"партии #{lot2}", post.Error);
        Assert.Empty(await host.MovementsAsync(DocumentType.Sale, secondSaleId));

        // Партия другого товара не принимается уже на сохранении черновика.
        var wrongProduct = await host.Documents.SaveDraftAsync(DocumentType.Sale, null, new DocumentInput
        {
            DocDate = WmsTestHost.D(4),
            WarehouseId = host.WarehouseMain,
            Lines = { WmsTestHost.L(host.ProductTwo, 1m, 100m, lotId: lot1) }
        });
        Assert.False(wrongProduct.IsSuccess);
        Assert.Contains("другому товару", wrongProduct.Error);
    }
}
