using Wms.Application.Models;
using Wms.Domain.Enums;

namespace Wms.Tests;

public class ProductSearchTests
{
    [Fact]
    public async Task Search_ByPartialName_IsCaseInsensitive()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();
        var id = await host.AddProductAsync("SKU-100", "Термокружка 500 мл", host.UnitSh);

        var result = await host.ProductSearch.SearchAsync(new ProductSearchQuery { Text = "ТЕРМОКРУЖ" });

        var item = Assert.Single(result.Items);
        Assert.Equal(id, item.ProductId);
        Assert.Equal("SKU-100", item.Sku);
        Assert.Equal("Термокружка 500 мл", item.Name);
        Assert.Equal("шт", item.UnitShortName);
    }

    [Fact]
    public async Task Search_ByTwoWordsInAnyOrder_FindsCompoundName()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();
        var id = await host.AddProductAsync("SKU-101", "Термокружка 500 мл", host.UnitSh);

        var result = await host.ProductSearch.SearchAsync(new ProductSearchQuery { Text = "  кружка   термо  " });

        var item = Assert.Single(result.Items);
        Assert.Equal(id, item.ProductId);
    }

    [Fact]
    public async Task Search_ByMarketplaceExternalSku_FindsProduct()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();
        var id = await host.AddProductAsync("SKU-102", "Куртка зимняя", host.UnitSh);
        var saved = await host.Catalog.SaveMarketplaceSkuAsync(new MarketplaceSkuInput
        {
            ProductId = id,
            Marketplace = Marketplace.Ozon,
            ExternalSku = "OZ-SEARCH-777"
        });
        Assert.True(saved.IsSuccess, saved.Error);

        var result = await host.ProductSearch.SearchAsync(new ProductSearchQuery { Text = "oz-search-777" });

        var item = Assert.Single(result.Items);
        Assert.Equal(id, item.ProductId);
        Assert.Contains("Ozon: OZ-SEARCH-777", item.MarketplaceSkus);
    }

    [Fact]
    public async Task Search_OnlyInStock_UsesSelectedWarehouse_AndDoesNotMixWarehouses()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();
        var zeroProduct = await host.AddProductAsync("SKU-103", "Товар без остатка", host.UnitSh);
        var fboProduct = await host.AddProductAsync("SKU-104", "Товар только на ФБО", host.UnitSh);

        await host.ReceiptAsync(WmsTestHost.D(1), host.WarehouseMain, WmsTestHost.L(host.ProductOne, 5m, 100m));
        await host.ReceiptAsync(WmsTestHost.D(1), host.WarehouseFbo, WmsTestHost.L(host.ProductTwo, 7m, 200m));
        await host.ReceiptAsync(WmsTestHost.D(1), host.WarehouseFbo, WmsTestHost.L(fboProduct, 3m, 50m));

        var main = await host.ProductSearch.SearchAsync(new ProductSearchQuery
        {
            WarehouseId = host.WarehouseMain,
            OnlyInStock = true
        });

        Assert.Contains(main.Items, i => i.ProductId == host.ProductOne && i.StockAtWarehouse == 5m);
        Assert.DoesNotContain(main.Items, i => i.ProductId == host.ProductTwo);
        Assert.DoesNotContain(main.Items, i => i.ProductId == zeroProduct);
        Assert.DoesNotContain(main.Items, i => i.ProductId == fboProduct);
        Assert.Equal(100m, main.Items.Single(i => i.ProductId == host.ProductOne).LastPurchasePrice);

        var fbo = await host.ProductSearch.SearchAsync(new ProductSearchQuery
        {
            WarehouseId = host.WarehouseFbo,
            OnlyInStock = true
        });

        Assert.Contains(fbo.Items, i => i.ProductId == host.ProductTwo && i.StockAtWarehouse == 7m);
        Assert.Contains(fbo.Items, i => i.ProductId == fboProduct && i.StockAtWarehouse == 3m);
        Assert.DoesNotContain(fbo.Items, i => i.ProductId == host.ProductOne);
        Assert.DoesNotContain(fbo.Items, i => i.ProductId == zeroProduct);
    }

    [Fact]
    public async Task Search_IncludeInactive_ControlsArchivedProducts()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();
        var archivedId = await host.AddProductAsync("ARC-001", "Архивный тостер", host.UnitSh, isActive: false);

        var hidden = await host.ProductSearch.SearchAsync(new ProductSearchQuery { Text = "тостер" });
        Assert.DoesNotContain(hidden.Items, i => i.ProductId == archivedId);

        var shown = await host.ProductSearch.SearchAsync(new ProductSearchQuery
        {
            Text = "тостер",
            IncludeInactive = true
        });
        var item = Assert.Single(shown.Items);
        Assert.Equal(archivedId, item.ProductId);
        Assert.False(item.IsActive);
    }

    [Fact]
    public async Task Search_Pagination_ReturnsDisjointPagesCoveringTotalCount()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();
        for (var i = 1; i <= 60; i++)
        {
            await host.AddProductAsync($"PAGE-{i:000}", $"Товар страницы {i}", host.UnitSh);
        }

        var first = await host.ProductSearch.SearchAsync(new ProductSearchQuery
        {
            Text = "страницы",
            Sort = ProductSearchSort.Sku,
            Take = 50,
            Skip = 0
        });
        var second = await host.ProductSearch.SearchAsync(new ProductSearchQuery
        {
            Text = "страницы",
            Sort = ProductSearchSort.Sku,
            Take = 50,
            Skip = 50
        });

        Assert.Equal(60, first.TotalCount);
        Assert.Equal(50, first.Items.Count);
        Assert.True(first.HasMore);
        Assert.Equal(10, second.Items.Count);
        Assert.False(second.HasMore);

        var firstIds = first.Items.Select(i => i.ProductId).ToHashSet();
        var secondIds = second.Items.Select(i => i.ProductId).ToHashSet();
        Assert.Empty(firstIds.Intersect(secondIds));
        Assert.Equal(first.TotalCount, firstIds.Count + secondIds.Count);
    }

    [Fact]
    public async Task Search_EmptyQuery_ReturnsProductsSortedBySku()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        var result = await host.ProductSearch.SearchAsync(new ProductSearchQuery());

        Assert.NotEmpty(result.Items);
        Assert.True(result.TotalCount >= 2);
        Assert.Equal(result.Items.OrderBy(i => i.Sku, StringComparer.Ordinal).Select(i => i.Sku),
            result.Items.Select(i => i.Sku));
    }

    [Fact]
    public async Task Search_Ranking_PrefersExactSkuOverPartialNameMatch()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();
        var exactId = await host.AddProductAsync("FIND-777", "Обычный товар", host.UnitSh);
        await host.AddProductAsync("OTHER-777", "FIND-777 в названии", host.UnitSh);

        var result = await host.ProductSearch.SearchAsync(new ProductSearchQuery { Text = "FIND-777" });

        Assert.True(result.Items.Count >= 2);
        Assert.Equal(exactId, result.Items[0].ProductId);
    }

    [Fact]
    public async Task Search_SortStockDesc_AndUnitMarketplaceFilters_WorkInSql()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();
        var pcs = await host.AddProductAsync("FIL-001", "Фильтр штучный", host.UnitSh);
        var kg = await host.AddProductAsync("FIL-002", "Фильтр весовой", host.UnitKg);

        await host.ReceiptAsync(WmsTestHost.D(1), host.WarehouseMain,
            WmsTestHost.L(pcs, 10m, 100m),
            WmsTestHost.L(kg, 2m, 200m));

        var savedSku = await host.Catalog.SaveMarketplaceSkuAsync(new MarketplaceSkuInput
        {
            ProductId = pcs, Marketplace = Marketplace.Wildberries, ExternalSku = "WB-FILTER-1"
        });
        Assert.True(savedSku.IsSuccess, savedSku.Error);

        var byStock = await host.ProductSearch.SearchAsync(new ProductSearchQuery
        {
            WarehouseId = host.WarehouseMain,
            Sort = ProductSearchSort.StockDesc
        });
        Assert.Equal(pcs, byStock.Items[0].ProductId);

        var byStockWithoutWarehouse = await host.ProductSearch.SearchAsync(new ProductSearchQuery
        {
            Sort = ProductSearchSort.StockDesc
        });
        Assert.Equal(pcs, byStockWithoutWarehouse.Items[0].ProductId);

        var byUnit = await host.ProductSearch.SearchAsync(new ProductSearchQuery { UnitId = host.UnitKg });
        Assert.Contains(byUnit.Items, i => i.ProductId == kg);
        Assert.DoesNotContain(byUnit.Items, i => i.ProductId == pcs);

        var byMarketplace = await host.ProductSearch.SearchAsync(new ProductSearchQuery
        {
            Marketplace = Marketplace.Wildberries
        });
        Assert.Contains(byMarketplace.Items, i => i.ProductId == pcs);
        Assert.DoesNotContain(byMarketplace.Items, i => i.ProductId == kg);
    }

    [Fact]
    public async Task Search_NumericQuery_MatchesSkuAndBarcode_PreferringExactBarcode()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();
        var barcodeId = await host.AddProductAsync(
            "BC-001", "Товар со штрихкодом", host.UnitSh, barcode: "4600012345678");
        var skuMatchId = await host.AddProductAsync(
            "4600012345678-2", "Товар с цифрами в SKU", host.UnitSh);

        var result = await host.ProductSearch.SearchAsync(new ProductSearchQuery { Text = "4600012345678" });

        Assert.True(result.Items.Count >= 2);
        Assert.Equal(barcodeId, result.Items[0].ProductId);
        Assert.Equal("4600012345678", result.Items[0].Barcode);
        Assert.Contains(result.Items, i => i.ProductId == skuMatchId);
        Assert.DoesNotContain(result.Items, i => i.ProductId == host.ProductTwo);
    }
}
