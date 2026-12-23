using Wms.Application.Models;
using Wms.Domain.Entities;
using Wms.Domain.Enums;

namespace Wms.Tests;

public class ExpensesAndProfitTests
{
    private static async Task<int> KindIdAsync(WmsTestHost host, string code)
    {
        var kinds = await host.Expenses.GetKindsAsync();
        return kinds.Single(k => k.Code == code).Id;
    }

    [Fact]
    public async Task Expense_PostedEntersVariableOrIndirect_DraftExcluded_ReversalPairsToZero()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        var commissionId = await KindIdAsync(host, ExpenseKindCatalog.Commission);
        var advertisingId = await KindIdAsync(host, ExpenseKindCatalog.Advertising);

        var posted = await host.Expenses.CreateAsync(new ExpenseInput
        {
            ExpenseKindId = commissionId,
            ExpenseDate = WmsTestHost.D(2),
            Amount = 100m,
            Marketplace = Marketplace.Ozon,
            Post = true
        });
        Assert.True(posted.IsSuccess, posted.Error);

        var draft = await host.Expenses.CreateAsync(new ExpenseInput
        {
            ExpenseKindId = advertisingId,
            ExpenseDate = WmsTestHost.D(2),
            Amount = 50m,
            Post = false
        });
        Assert.True(draft.IsSuccess, draft.Error);

        var indirect = await host.Expenses.CreateAsync(new ExpenseInput
        {
            ExpenseKindId = advertisingId,
            ExpenseDate = WmsTestHost.D(3),
            Amount = 40m,
            Post = true
        });
        Assert.True(indirect.IsSuccess, indirect.Error);

        var dash = await host.DashboardAsync(WmsTestHost.D(1), WmsTestHost.D(5));
        Assert.Equal(100m, dash.VariableExpenses);
        Assert.Equal(40m, dash.IndirectExpenses);
        Assert.Equal(-100m, dash.ContributionProfit);
        Assert.Equal(-140m, dash.NetProfit);

        var list = await host.Expenses.ListAsync(new ExpenseFilter
        {
            From = WmsTestHost.D(1),
            To = WmsTestHost.D(5)
        });
        Assert.Equal(3, list.Rows.Count);
        Assert.Equal(140m, list.Total); // черновик не входит в итог отчётного списка

        var reversed = await host.Expenses.ReverseAsync(indirect.Value);
        Assert.True(reversed.IsSuccess, reversed.Error);

        await using (var uow = host.UowFactory.Create())
        {
            var all = await uow.Expenses.GetAllAsync();
            var original = all.Single(e => e.Id == indirect.Value);
            var reversal = all.Single(e => e.Id == reversed.Value);
            Assert.Equal(40m, original.Amount);
            Assert.Equal(-40m, reversal.Amount);
            Assert.Equal(original.Id, reversal.ReversalOfEntryId);
            Assert.Equal(0m, all.Where(e => e.Id == original.Id || e.ReversalOfEntryId == original.Id).Sum(e => e.Amount));
        }

        var afterReversal = await host.DashboardAsync(WmsTestHost.D(1), WmsTestHost.D(5));
        Assert.Equal(100m, afterReversal.VariableExpenses);
        Assert.Equal(0m, afterReversal.IndirectExpenses);
        Assert.Equal(-100m, afterReversal.NetProfit);
    }

    [Fact]
    public async Task SaleForm_RepeatedSaveWithSameCharges_DoesNotDuplicateExpenses()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();
        await host.ReceiptAsync(WmsTestHost.D(1), WmsTestHost.L(host.ProductOne, 10m, 100m));

        var saleId = await host.SaleAsync(WmsTestHost.D(2),
            WmsTestHost.L(host.ProductOne, 4m, 300m, marketplace: Marketplace.Ozon, externalOrderId: "OZ-1"));

        var save = await host.Expenses.SaveSaleChargesAsync(saleId, 50m, 20m, Marketplace.Ozon, "OZ-1");
        Assert.True(save.IsSuccess, save.Error);

        // Повторное сохранение тех же сумм (как при повторном сохранении формы) — без дублей.
        var again = await host.Expenses.SaveSaleChargesAsync(saleId, 50m, 20m, Marketplace.Ozon, "OZ-1");
        Assert.True(again.IsSuccess, again.Error);

        await using (var uow = host.UowFactory.Create())
        {
            var entries = await uow.Expenses.ListBySaleAsync(saleId);
            Assert.Equal(2, entries.Count);
            var commission = entries.Single(e => e.ExternalKey == $"sale:{saleId}:commission");
            var logistics = entries.Single(e => e.ExternalKey == $"sale:{saleId}:logistics");
            Assert.Equal(50m, commission.Amount);
            Assert.Equal(20m, logistics.Amount);
            Assert.All(entries, e => Assert.Equal(ExpenseSource.SaleForm, e.Source));
            Assert.All(entries, e => Assert.Equal(Marketplace.Ozon, e.Marketplace));
        }

        // Изменение суммы: исходная сторнируется, создаётся новая запись.
        var updated = await host.Expenses.SaveSaleChargesAsync(saleId, 60m, 20m, Marketplace.Ozon, "OZ-1");
        Assert.True(updated.IsSuccess, updated.Error);
        await using (var uow = host.UowFactory.Create())
        {
            var entries = await uow.Expenses.ListBySaleAsync(saleId);
            Assert.Equal(4, entries.Count); // 2 исходные + сторно комиссии + новая комиссия
            var commissionEntries = entries.Where(e => e.Kind!.Code == ExpenseKindCatalog.Commission).ToList();
            Assert.Equal(60m, commissionEntries.Where(e => e.ReversalOfEntryId == null && !entries.Any(r => r.ReversalOfEntryId == e.Id)).Sum(e => e.Amount));
            Assert.Equal(60m, commissionEntries.Sum(e => e.Amount)); // 50 - 50 + 60
        }
    }

    [Fact]
    public async Task SaleReversal_AutomaticallyReversesLinkedExpenses()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();
        await host.ReceiptAsync(WmsTestHost.D(1), WmsTestHost.L(host.ProductOne, 10m, 100m));

        var saleId = await host.CreateDraftAsync(DocumentType.Sale, WmsTestHost.D(2), host.WarehouseMain,
            WmsTestHost.L(host.ProductOne, 4m, 300m, marketplace: Marketplace.Wildberries, externalOrderId: "WB-1"));
        var edit = await host.Documents.SaveDraftAsync(DocumentType.Sale, saleId, new DocumentInput
        {
            DocDate = WmsTestHost.D(2),
            WarehouseId = host.WarehouseMain,
            Marketplace = Marketplace.Wildberries,
            CommissionAmount = 50m,
            LogisticsAmount = 20m,
            Lines = { WmsTestHost.L(host.ProductOne, 4m, 300m, marketplace: Marketplace.Wildberries, externalOrderId: "WB-1") }
        });
        Assert.True(edit.IsSuccess, edit.Error);
        var post = await host.Posting.PostAsync(DocumentType.Sale, saleId);
        Assert.True(post.IsSuccess, post.Error);

        await using (var uow = host.UowFactory.Create())
        {
            var before = await uow.Expenses.ListBySaleAsync(saleId);
            Assert.Equal(2, before.Count);
            Assert.Contains(before, e => e.ExternalKey == $"sale:{saleId}:commission" && e.Amount == 50m);
            Assert.Contains(before, e => e.ExternalKey == $"sale:{saleId}:logistics" && e.Amount == 20m);
        }

        var reverse = await host.Posting.ReverseAsync(DocumentType.Sale, saleId);
        Assert.True(reverse.IsSuccess, reverse.Error);

        await using (var uow = host.UowFactory.Create())
        {
            var entries = await uow.Expenses.ListBySaleAsync(saleId);
            Assert.Equal(4, entries.Count);
            var originals = entries.Where(e => e.ReversalOfEntryId is null).ToList();
            Assert.Equal(2, originals.Count);
            foreach (var original in originals)
            {
                var reversal = entries.Single(e => e.ReversalOfEntryId == original.Id);
                Assert.Equal(-original.Amount, reversal.Amount);
                Assert.Equal(original.ExpenseKindId, reversal.ExpenseKindId);
            }
            Assert.Equal(0m, entries.Sum(e => e.Amount));
        }

        var dash = await host.DashboardAsync(WmsTestHost.D(1), WmsTestHost.D(5));
        Assert.Equal(0m, dash.Revenue);
        Assert.Equal(0m, dash.VariableExpenses);
        Assert.Equal(0m, dash.NetProfit);
    }

    [Fact]
    public async Task ThreeProfitStages_MatchManualCalculation_AndZeroRevenueHasEmptyMargin()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();
        await host.ReceiptAsync(WmsTestHost.D(1), WmsTestHost.L(host.ProductOne, 10m, 100m));
        await host.SaleAsync(WmsTestHost.D(2), WmsTestHost.L(host.ProductOne, 4m, 300m));

        var commissionId = await KindIdAsync(host, ExpenseKindCatalog.Commission);
        var advertisingId = await KindIdAsync(host, ExpenseKindCatalog.Advertising);
        var storageId = await KindIdAsync(host, ExpenseKindCatalog.Storage);

        Assert.True((await host.Expenses.CreateAsync(new ExpenseInput
        {
            ExpenseKindId = commissionId, ExpenseDate = WmsTestHost.D(2), Amount = 120m, Post = true
        })).IsSuccess);
        Assert.True((await host.Expenses.CreateAsync(new ExpenseInput
        {
            ExpenseKindId = advertisingId, ExpenseDate = WmsTestHost.D(2), Amount = 200m, Post = true
        })).IsSuccess);
        Assert.True((await host.Expenses.CreateAsync(new ExpenseInput
        {
            ExpenseKindId = storageId, ExpenseDate = WmsTestHost.D(3), Amount = 50m, Post = true
        })).IsSuccess);

        var d = await host.DashboardAsync(WmsTestHost.D(1), WmsTestHost.D(5));
        Assert.Equal(1200m, d.Revenue);
        Assert.Equal(400m, d.Cogs);
        Assert.Equal(800m, d.GrossProfit);
        Assert.Equal(800m / 1200m * 100m, d.GrossMarginPercent);
        Assert.Equal(120m, d.VariableExpenses);
        Assert.Equal(680m, d.ContributionProfit);
        Assert.Equal(680m / 1200m * 100m, d.ContributionMarginPercent);
        Assert.Equal(250m, d.IndirectExpenses);
        Assert.Equal(430m, d.NetProfit);
        Assert.Equal(430m / 1200m * 100m, d.NetMarginPercent);

        // Месяц только с рекламой: выручки нет, маржи пустые, убыток показывается.
        Assert.True((await host.Expenses.CreateAsync(new ExpenseInput
        {
            ExpenseKindId = advertisingId, ExpenseDate = WmsTestHost.D(20), Amount = 300m, Post = true
        })).IsSuccess);

        var quiet = await host.DashboardAsync(WmsTestHost.D(15), WmsTestHost.D(25));
        Assert.Equal(0m, quiet.Revenue);
        Assert.Null(quiet.GrossMarginPercent);
        Assert.Null(quiet.ContributionMarginPercent);
        Assert.Null(quiet.NetMarginPercent);
        Assert.Equal(-300m, quiet.NetProfit);
    }

    [Fact]
    public async Task MarketplaceBreakdown_RowsSumToTotal_AndWithoutMarketplaceRowIsPreserved()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();
        await host.ReceiptAsync(WmsTestHost.D(1), WmsTestHost.L(host.ProductOne, 20m, 100m));

        await host.SaleAsync(WmsTestHost.D(2),
            WmsTestHost.L(host.ProductOne, 2m, 300m, marketplace: Marketplace.Ozon, externalOrderId: "OZ-1"));
        await host.SaleAsync(WmsTestHost.D(3),
            WmsTestHost.L(host.ProductOne, 3m, 200m, marketplace: Marketplace.Wildberries, externalOrderId: "WB-1"));
        await host.SaleAsync(WmsTestHost.D(4),
            WmsTestHost.L(host.ProductOne, 1m, 150m));

        var commissionId = await KindIdAsync(host, ExpenseKindCatalog.Commission);
        var advertisingId = await KindIdAsync(host, ExpenseKindCatalog.Advertising);
        Assert.True((await host.Expenses.CreateAsync(new ExpenseInput
        {
            ExpenseKindId = commissionId, ExpenseDate = WmsTestHost.D(2), Amount = 60m,
            Marketplace = Marketplace.Ozon, Post = true
        })).IsSuccess);
        Assert.True((await host.Expenses.CreateAsync(new ExpenseInput
        {
            ExpenseKindId = advertisingId, ExpenseDate = WmsTestHost.D(2), Amount = 80m, Post = true
        })).IsSuccess);

        var dash = await host.DashboardAsync(WmsTestHost.D(1), WmsTestHost.D(5));
        var b = await host.Reports.GetMarketplaceBreakdownAsync(WmsTestHost.D(1), WmsTestHost.D(5));

        Assert.Equal(dash.Revenue, b.Total.Revenue);
        Assert.Equal(dash.Cogs, b.Total.Cogs);
        Assert.Equal(dash.GrossProfit, b.Total.GrossProfit);
        Assert.Equal(dash.VariableExpenses, b.Total.VariableExpenses);
        Assert.Equal(dash.ContributionProfit, b.Total.ContributionProfit);
        Assert.Equal(dash.IndirectExpenses, b.Total.IndirectExpenses);
        Assert.Equal(dash.NetProfit, b.Total.NetProfit);

        Assert.Equal(b.Total.Revenue, b.Rows.Sum(r => r.Revenue));
        Assert.Equal(b.Total.Cogs, b.Rows.Sum(r => r.Cogs));
        Assert.Equal(b.Total.NetProfit, b.Rows.Sum(r => r.NetProfit));

        var noMp = b.Rows.Single(r => r.Marketplace is null);
        Assert.Equal("Вне площадок", noMp.Label);
        Assert.Equal(150m, noMp.Revenue);
        Assert.Equal(80m, noMp.IndirectExpenses);
        Assert.Equal(80m, noMp.UnallocatedIndirectExpenses);
        Assert.Contains(b.Rows, r => r.Marketplace == Marketplace.Ozon && r.Revenue == 600m);
        Assert.Contains(b.Rows, r => r.Marketplace == Marketplace.Wildberries && r.Revenue == 600m);

        // Фильтр по одной площадке пересчитывает и карточки, и разрез.
        var ozonFilter = new Marketplace?[] { Marketplace.Ozon };
        var filteredDash = await host.Reports.GetDashboardAsync(WmsTestHost.D(1), WmsTestHost.D(5), null, ozonFilter);
        var filteredBreakdown = await host.Reports.GetMarketplaceBreakdownAsync(
            WmsTestHost.D(1), WmsTestHost.D(5), null, ozonFilter);
        Assert.Equal(600m, filteredDash.Revenue);
        Assert.Equal(60m, filteredDash.VariableExpenses);
        Assert.Equal(filteredDash.NetProfit, filteredBreakdown.Total.NetProfit);
        Assert.Equal(filteredDash.Revenue, filteredBreakdown.Total.Revenue);
    }

    [Fact]
    public async Task ProductProfitability_AllocatedIndirectMatchesPeriodTotal_AndNetProfitReconciles()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();
        await host.ReceiptAsync(
            WmsTestHost.D(1),
            WmsTestHost.L(host.ProductOne, 10m, 100m),
            WmsTestHost.L(host.ProductTwo, 10m, 50m));

        var saleId = await host.SaleAsync(WmsTestHost.D(2),
            WmsTestHost.L(host.ProductOne, 4m, 300m),
            WmsTestHost.L(host.ProductTwo, 2m, 100m));

        var commissionId = await KindIdAsync(host, ExpenseKindCatalog.Commission);
        var logisticsId = await KindIdAsync(host, ExpenseKindCatalog.Logistics);
        var advertisingId = await KindIdAsync(host, ExpenseKindCatalog.Advertising);

        Assert.True((await host.Expenses.CreateAsync(new ExpenseInput
        {
            ExpenseKindId = commissionId, ExpenseDate = WmsTestHost.D(2), Amount = 100m,
            ProductId = host.ProductOne, Post = true
        })).IsSuccess);
        Assert.True((await host.Expenses.CreateAsync(new ExpenseInput
        {
            ExpenseKindId = logisticsId, ExpenseDate = WmsTestHost.D(2), Amount = 14m,
            SaleId = saleId, Post = true
        })).IsSuccess);
        Assert.True((await host.Expenses.CreateAsync(new ExpenseInput
        {
            ExpenseKindId = advertisingId, ExpenseDate = WmsTestHost.D(2), Amount = 280m, Post = true
        })).IsSuccess);

        var query = new ProductProfitabilityQuery
        {
            From = WmsTestHost.D(1),
            To = WmsTestHost.D(5),
            Take = 50
        };
        var result = await host.Reports.GetProductProfitabilityAsync(query);
        var dash = await host.DashboardAsync(WmsTestHost.D(1), WmsTestHost.D(5));

        Assert.Equal(2, result.Rows.Count);
        Assert.Equal(dash.IndirectExpenses, result.TotalAllocatedIndirect);
        Assert.Equal(dash.IndirectExpenses, result.Rows.Sum(r => r.AllocatedIndirect));
        Assert.Equal(dash.NetProfit, result.Rows.Sum(r => r.ProfitWithAllocated));

        var p1 = result.Rows.Single(r => r.ProductId == host.ProductOne);
        var p2 = result.Rows.Single(r => r.ProductId == host.ProductTwo);
        Assert.Equal(1200m, p1.Revenue);
        Assert.Equal(400m, p1.Cost);
        Assert.Equal(112m, p1.DirectExpenses); // 100 товар + 12 доля логистики продажи
        Assert.Equal(240m, p1.AllocatedIndirect); // 1200 / 1400 * 280
        Assert.Equal(448m, p1.ProfitWithAllocated); // 800 - 112 - 240

        Assert.Equal(200m, p2.Revenue);
        Assert.Equal(100m, p2.Cost);
        Assert.Equal(2m, p2.DirectExpenses);
        Assert.Equal(40m, p2.AllocatedIndirect);
        Assert.Equal(58m, p2.ProfitWithAllocated); // 100 - 2 - 40

        // Сортировка по умолчанию — по прибыли после прямых по убыванию.
        Assert.True(result.Rows[0].ProfitAfterDirect >= result.Rows[1].ProfitAfterDirect);

        // Поиск идёт через общий сервис поиска товаров.
        var filtered = await host.Reports.GetProductProfitabilityAsync(new ProductProfitabilityQuery
        {
            From = WmsTestHost.D(1),
            To = WmsTestHost.D(5),
            Text = "Кофе"
        });
        Assert.Single(filtered.Rows);
        Assert.Equal(host.ProductTwo, filtered.Rows[0].ProductId);
    }

    [Fact]
    public async Task GrossProfitDrilldown_TotalMarginEqualsDashboardMargin()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();
        await host.ReceiptAsync(WmsTestHost.D(1), WmsTestHost.L(host.ProductOne, 10m, 100m));
        await host.SaleAsync(WmsTestHost.D(2), WmsTestHost.L(host.ProductOne, 4m, 300m));
        await host.SaleAsync(WmsTestHost.D(2), WmsTestHost.L(host.ProductOne, 2m, 250m));

        var dash = await host.DashboardAsync(WmsTestHost.D(1), WmsTestHost.D(5));
        var gross = await host.DrillAsync(DrilldownMetrics.GrossProfit, WmsTestHost.D(1), WmsTestHost.D(5));

        Assert.NotNull(gross.TotalMarginPercent);
        Assert.Equal(dash.GrossMarginPercent, gross.TotalMarginPercent);
        Assert.Equal(dash.GrossProfit / dash.Revenue * 100m, gross.TotalMarginPercent);
        Assert.Equal(gross.TotalMarginPercent, gross.Total / gross.Rows.Sum(r => r.Revenue ?? 0m) * 100m);
    }

    [Fact]
    public async Task RevenueDrilldown_QuantityTotalsAreGroupedByOkei_AndNeverMixed()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();
        await host.ReceiptAsync(
            WmsTestHost.D(1),
            WmsTestHost.L(host.ProductOne, 10m, 100m),
            WmsTestHost.L(host.ProductTwo, 23m, 200m));

        await host.SaleAsync(
            WmsTestHost.D(2),
            WmsTestHost.L(host.ProductOne, 10m, 300m),
            WmsTestHost.L(host.ProductTwo, 23m, 500m));

        var revenue = await host.DrillAsync(DrilldownMetrics.Revenue, WmsTestHost.D(1), WmsTestHost.D(5));
        Assert.Equal(2, revenue.QuantityByUnit.Count);
        var pcs = revenue.QuantityByUnit.Single(q => q.OkeiCode == "796");
        var kg = revenue.QuantityByUnit.Single(q => q.OkeiCode == "166");
        Assert.Equal(10m, pcs.Quantity);
        Assert.Equal("шт", pcs.ShortName);
        Assert.Equal(23m, kg.Quantity);
        Assert.Equal("кг", kg.ShortName);
        Assert.DoesNotContain(revenue.QuantityByUnit, q => q.Quantity == 33m);

        var cogs = await host.DrillAsync(DrilldownMetrics.Cogs, WmsTestHost.D(1), WmsTestHost.D(5));
        Assert.Equal(2, cogs.QuantityByUnit.Count);
        Assert.DoesNotContain(cogs.QuantityByUnit, q => q.Quantity == 33m);
    }

    [Fact]
    public async Task DuplicateBarcode_IsRejected_AndBarcodeSearchReturnsOneItem()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        var first = await host.Catalog.SaveProductAsync(new ProductInput
        {
            Sku = "BC-100",
            Name = "Товар со штрихкодом",
            UnitId = host.UnitSh,
            VatRate = 20m,
            Barcode = "4600099999991",
            IsActive = true
        });
        Assert.True(first.IsSuccess, first.Error);

        var duplicate = await host.Catalog.SaveProductAsync(new ProductInput
        {
            Sku = "BC-101",
            Name = "Дубль штрихкода",
            UnitId = host.UnitSh,
            VatRate = 20m,
            Barcode = "4600099999991",
            IsActive = true
        });
        Assert.False(duplicate.IsSuccess);
        Assert.Contains("штрихкод", duplicate.Error, StringComparison.OrdinalIgnoreCase);

        // Пустой штрихкод у нескольких товаров допустим.
        var noBarcode1 = await host.AddProductAsync("BC-102", "Без штрихкода 1", host.UnitSh);
        var noBarcode2 = await host.AddProductAsync("BC-103", "Без штрихкода 2", host.UnitSh);
        Assert.True(noBarcode1 > 0 && noBarcode2 > 0);

        var found = await host.ProductSearch.SearchAsync(new ProductSearchQuery { Text = "4600099999991" });
        var item = Assert.Single(found.Items);
        Assert.Equal(first.Value, item.ProductId);
    }

    [Fact]
    public async Task DocumentSearch_ByNumber_FindsDocument()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();
        await host.ReceiptAsync(WmsTestHost.D(1), WmsTestHost.L(host.ProductOne, 5m, 100m));

        var save = await host.Documents.SaveDraftAsync(DocumentType.Sale, null, new DocumentInput
        {
            Number = "SALE-FIND-77",
            DocDate = WmsTestHost.D(2),
            WarehouseId = host.WarehouseMain,
            Lines = { WmsTestHost.L(host.ProductOne, 1m, 200m) }
        });
        Assert.True(save.IsSuccess, save.Error);
        var saleId = save.Value;

        var results = await host.Queries.SearchAsync("FIND-77");
        var doc = Assert.Single(results);
        Assert.Equal(DocumentType.Sale, doc.DocType);
        Assert.Equal(saleId, doc.Id);
        Assert.Equal("SALE-FIND-77", doc.Number);

        Assert.Empty(await host.Queries.SearchAsync("  "));
    }

    [Fact]
    public async Task ProductProfitability_UnallocatedVariableAndDirectIndirect_SettleWithDashboard()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();
        await host.ReceiptAsync(
            WmsTestHost.D(1),
            WmsTestHost.L(host.ProductOne, 10m, 100m),
            WmsTestHost.L(host.ProductTwo, 10m, 50m));

        var saleId = await host.SaleAsync(WmsTestHost.D(2),
            WmsTestHost.L(host.ProductOne, 4m, 300m),
            WmsTestHost.L(host.ProductTwo, 2m, 100m));

        var commissionId = await KindIdAsync(host, ExpenseKindCatalog.Commission);
        var lastMileId = await KindIdAsync(host, ExpenseKindCatalog.LastMile);
        var storageId = await KindIdAsync(host, ExpenseKindCatalog.Storage);
        var advertisingId = await KindIdAsync(host, ExpenseKindCatalog.Advertising);

        // Прямая переменная затрата на товар.
        Assert.True((await host.Expenses.CreateAsync(new ExpenseInput
        {
            ExpenseKindId = commissionId, ExpenseDate = WmsTestHost.D(2), Amount = 100m,
            ProductId = host.ProductOne, Post = true
        })).IsSuccess);
        // Переменная затрата без привязки — должна выйти отдельной строкой, не теряясь.
        Assert.True((await host.Expenses.CreateAsync(new ExpenseInput
        {
            ExpenseKindId = lastMileId, ExpenseDate = WmsTestHost.D(2), Amount = 30m, Post = true
        })).IsSuccess);
        // Косвенная затрата, напрямую привязанная к товару — не распределяется повторно.
        Assert.True((await host.Expenses.CreateAsync(new ExpenseInput
        {
            ExpenseKindId = storageId, ExpenseDate = WmsTestHost.D(2), Amount = 50m,
            ProductId = host.ProductOne, Post = true
        })).IsSuccess);
        // Косвенная без привязки — распределяется по выручке.
        Assert.True((await host.Expenses.CreateAsync(new ExpenseInput
        {
            ExpenseKindId = advertisingId, ExpenseDate = WmsTestHost.D(2), Amount = 280m, Post = true
        })).IsSuccess);

        var dash = await host.DashboardAsync(WmsTestHost.D(1), WmsTestHost.D(5));
        var result = await host.Reports.GetProductProfitabilityAsync(new ProductProfitabilityQuery
        {
            From = WmsTestHost.D(1), To = WmsTestHost.D(5), Take = 50
        });

        Assert.Equal(130m, dash.VariableExpenses); // 100 прямая + 30 нераспределённая
        Assert.Equal(330m, dash.IndirectExpenses); // 50 прямая + 280 распределяемая
        Assert.Equal(440m, dash.NetProfit);        // 900 - 130 - 330

        Assert.Equal(30m, result.UnallocatedVariableExpenses);
        Assert.Equal(330m, result.TotalIndirectExpenses);
        Assert.Equal(280m, result.TotalAllocatedIndirect); // напрямую привязанная косвенная не перераспределена
        Assert.Equal(0m, result.UnallocatedIndirectExpenses);
        Assert.Equal(dash.NetProfit, result.TotalProfitAfterAllExpenses);

        var p1 = result.Rows.Single(r => r.ProductId == host.ProductOne);
        var p2 = result.Rows.Single(r => r.ProductId == host.ProductTwo);
        Assert.Equal(150m, p1.DirectExpenses); // 100 переменная + 50 косвенная напрямую
        Assert.Equal(240m, p1.AllocatedIndirect);
        Assert.Equal(410m, p1.ProfitWithAllocated); // 800 - 150 - 240
        Assert.Equal(40m, p2.AllocatedIndirect);
        Assert.Equal(60m, p2.ProfitWithAllocated); // 100 - 40
        Assert.Equal(dash.NetProfit, result.TotalProfitWithAllocated - result.UnallocatedVariableExpenses);
    }

    [Fact]
    public async Task TopProducts_Toggle_SortsByGrossProfitOrRevenue()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();
        await host.ReceiptAsync(
            WmsTestHost.D(1),
            WmsTestHost.L(host.ProductOne, 10m, 100m),
            WmsTestHost.L(host.ProductTwo, 10m, 50m));

        // ProductOne: выручка 1200, себестоимость 400, прибыль 800.
        // ProductTwo: выручка 1250, себестоимость 500, прибыль 750.
        await host.SaleAsync(WmsTestHost.D(2),
            WmsTestHost.L(host.ProductOne, 4m, 300m),
            WmsTestHost.L(host.ProductTwo, 10m, 125m));

        var byRevenue = await host.Reports.GetTopProductsAsync(
            WmsTestHost.D(1), WmsTestHost.D(5), null, 5, false, null);
        var byProfit = await host.Reports.GetTopProductsAsync(
            WmsTestHost.D(1), WmsTestHost.D(5), null, 5, true, null);

        // Выручка: 1250 > 1200; валовая прибыль: 800 > 750 — порядок зависит от выбранного показателя.
        Assert.Equal(host.ProductTwo, byRevenue[0].ProductId);
        Assert.Equal(host.ProductOne, byProfit[0].ProductId);
        Assert.Equal(800m, byProfit[0].Profit);
        Assert.Equal(750m, byProfit[1].Profit);
    }


    [Fact]
    public async Task ProfitStepDrilldowns_ReconcileWithDashboard_AndExposeExpenseEntries()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();
        await host.ReceiptAsync(WmsTestHost.D(1), WmsTestHost.L(host.ProductOne, 10m, 100m));
        await host.SaleAsync(WmsTestHost.D(2), WmsTestHost.L(host.ProductOne, 4m, 300m));

        var commissionId = await KindIdAsync(host, ExpenseKindCatalog.Commission);
        var advertisingId = await KindIdAsync(host, ExpenseKindCatalog.Advertising);
        Assert.True((await host.Expenses.CreateAsync(new ExpenseInput
        {
            ExpenseKindId = commissionId, ExpenseDate = WmsTestHost.D(2), Amount = 120m,
            Marketplace = Marketplace.Ozon, Post = true
        })).IsSuccess);
        Assert.True((await host.Expenses.CreateAsync(new ExpenseInput
        {
            ExpenseKindId = advertisingId, ExpenseDate = WmsTestHost.D(2), Amount = 200m,
            Marketplace = Marketplace.Ozon, Post = true
        })).IsSuccess);

        var dash = await host.DashboardAsync(WmsTestHost.D(1), WmsTestHost.D(5));
        var contribution = await host.DrillAsync(DrilldownMetrics.ContributionProfit, WmsTestHost.D(1), WmsTestHost.D(5));
        var net = await host.DrillAsync(DrilldownMetrics.NetProfit, WmsTestHost.D(1), WmsTestHost.D(5));
        var variable = await host.DrillAsync(DrilldownMetrics.VariableExpenses, WmsTestHost.D(1), WmsTestHost.D(5));
        var indirect = await host.DrillAsync(DrilldownMetrics.IndirectExpenses, WmsTestHost.D(1), WmsTestHost.D(5));

        Assert.Equal(dash.ContributionProfit, contribution.Total);
        Assert.Equal(dash.NetProfit, net.Total);
        Assert.Equal(contribution.Total, contribution.Rows.Sum(r => r.Amount));
        Assert.Equal(net.Total, net.Rows.Sum(r => r.Amount));
        Assert.Equal(dash.VariableExpenses, variable.Total);
        Assert.Equal(dash.IndirectExpenses, indirect.Total);
        Assert.Contains(contribution.Rows, r => r.ExpenseEntryId is not null && r.Amount == -120m);
        Assert.Contains(net.Rows, r => r.ExpenseEntryId is not null && r.Amount == -200m);
        Assert.Contains(variable.Rows, r => r.ExpenseEntryId is not null && r.Amount == 120m);

        // Фильтр по площадке применяется и к ступеням, и к детализации.
        var mp = new Marketplace?[] { Marketplace.Ozon };
        var mpDash = await host.Reports.GetDashboardAsync(WmsTestHost.D(1), WmsTestHost.D(5), null, mp);
        var mpNet = await host.Reports.GetDrilldownAsync(
            DrilldownMetrics.NetProfit, WmsTestHost.D(1), WmsTestHost.D(5), null, mp);
        Assert.Equal(mpDash.GrossProfit, mpDash.ContributionProfit + mpDash.VariableExpenses);
        Assert.Equal(mpDash.NetProfit, mpNet.Total);
    }

}
