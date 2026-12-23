using Wms.Application.Models;
using Wms.Domain.Enums;

namespace Wms.Tests;

public class DocumentAndCatalogTests
{
    [Fact]
    public async Task Numbering_IsSequentialPerType_And_UniqueWithinType()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        var r1 = await host.CreateDraftAsync(DocumentType.Receipt, WmsTestHost.D(1), host.WarehouseMain,
            WmsTestHost.L(host.ProductOne, 1m, 10m));
        var r2 = await host.CreateDraftAsync(DocumentType.Receipt, WmsTestHost.D(1), host.WarehouseMain,
            WmsTestHost.L(host.ProductOne, 1m, 10m));
        var s1 = await host.CreateDraftAsync(DocumentType.Sale, WmsTestHost.D(1), host.WarehouseMain,
            WmsTestHost.L(host.ProductOne, 1m, 20m));
        var s2 = await host.CreateDraftAsync(DocumentType.Sale, WmsTestHost.D(1), host.WarehouseMain,
            WmsTestHost.L(host.ProductOne, 1m, 20m));

        var receipts = await host.Queries.GetListAsync(DocumentType.Receipt);
        var sales = await host.Queries.GetListAsync(DocumentType.Sale);
        Assert.Equal(new[] { "REC-000001", "REC-000002" }, receipts.Select(d => d.Number).OrderBy(n => n));
        Assert.Equal(new[] { "SALE-000001", "SALE-000002" }, sales.Select(d => d.Number).OrderBy(n => n));

        // Номера уникальны в рамках типа, но не между типами (оба начинаются с 000001).
        Assert.Single(receipts, d => d.Id == r1);
        Assert.Single(receipts, d => d.Id == r2);
        Assert.Single(sales, d => d.Id == s1);
        Assert.Single(sales, d => d.Id == s2);

        // После удаления черновика новый номер продолжает максимум существующих.
        var delete = await host.Documents.DeleteDraftAsync(DocumentType.Receipt, r1);
        Assert.True(delete.IsSuccess, delete.Error);
        var r3 = await host.CreateDraftAsync(DocumentType.Receipt, WmsTestHost.D(1), host.WarehouseMain,
            WmsTestHost.L(host.ProductOne, 1m, 10m));
        var r3Details = await host.Documents.GetDraftAsync(DocumentType.Receipt, r3);
        Assert.True(r3Details.IsSuccess, r3Details.Error);
        Assert.Equal("REC-000003", r3Details.Value!.Number);

        // Явно заданный занятый номер отклоняется.
        var duplicateNumber = await host.Documents.SaveDraftAsync(DocumentType.Sale, null, new DocumentInput
        {
            Number = "SALE-000001",
            DocDate = WmsTestHost.D(1),
            WarehouseId = host.WarehouseMain,
            Lines = { WmsTestHost.L(host.ProductOne, 1m, 20m) }
        });
        Assert.False(duplicateNumber.IsSuccess);
        Assert.Contains("уже существует", duplicateNumber.Error);
    }

    [Fact]
    public async Task Draft_CanBeEdited_AndDeleted_But_PostedDocument_IsImmutable()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();
        await host.ReceiptAsync(WmsTestHost.D(1), WmsTestHost.L(host.ProductOne, 20m, 100m));

        var draftId = await host.CreateDraftAsync(DocumentType.Sale, WmsTestHost.D(2), host.WarehouseMain,
            WmsTestHost.L(host.ProductOne, 2m, 100m, marketplace: Marketplace.Ozon, externalOrderId: "ORD-10"));

        // Редактируем черновик: меняем количество, цену и внешний заказ; старые строки заменяются.
        var edit = await host.Documents.SaveDraftAsync(DocumentType.Sale, draftId, new DocumentInput
        {
            DocDate = WmsTestHost.D(3),
            WarehouseId = host.WarehouseMain,
            Comment = "Изменённый черновик",
            Lines =
            {
                WmsTestHost.L(host.ProductOne, 3m, 150m, marketplace: Marketplace.Wildberries, externalOrderId: "ORD-11"),
                WmsTestHost.L(host.ProductOne, 1m, 120m)
            }
        });
        Assert.True(edit.IsSuccess, edit.Error);
        Assert.Equal(draftId, edit.Value);

        var details = await host.Queries.GetDetailsAsync(DocumentType.Sale, draftId);
        Assert.NotNull(details);
        Assert.Equal(WmsTestHost.D(3), details.DocDate);
        Assert.Equal("Изменённый черновик", details.Comment);
        Assert.Equal(2, details.Lines.Count);
        Assert.Equal(450m + 120m, details.TotalAmount);
        Assert.Equal("ORD-11", details.Lines[0].ExternalOrderId);
        Assert.Equal(Marketplace.Wildberries, details.Lines[0].Marketplace);
        Assert.Empty(details.Movements);

        // После проведения редактирование, повторное проведение и удаление запрещены.
        var post = await host.Posting.PostAsync(DocumentType.Sale, draftId);
        Assert.True(post.IsSuccess, post.Error);

        var editPosted = await host.Documents.SaveDraftAsync(DocumentType.Sale, draftId, new DocumentInput
        {
            DocDate = WmsTestHost.D(3),
            WarehouseId = host.WarehouseMain,
            Lines = { WmsTestHost.L(host.ProductOne, 1m, 100m) }
        });
        Assert.False(editPosted.IsSuccess);
        Assert.Contains("только черновик", editPosted.Error);

        var deletePosted = await host.Documents.DeleteDraftAsync(DocumentType.Sale, draftId);
        Assert.False(deletePosted.IsSuccess);
        Assert.Contains("только черновик", deletePosted.Error);

        // Черновик удалить можно, и он исчезает из списка.
        var draft2 = await host.CreateDraftAsync(DocumentType.Issue, WmsTestHost.D(4), host.WarehouseMain,
            WmsTestHost.L(host.ProductOne, 1m));
        var deleteDraft = await host.Documents.DeleteDraftAsync(DocumentType.Issue, draft2);
        Assert.True(deleteDraft.IsSuccess, deleteDraft.Error);
        Assert.Empty(await host.Queries.GetListAsync(DocumentType.Issue));
    }

    [Fact]
    public async Task SaleDraft_Edit_CanReuseSameExternalOrderId_WithinSameDocument()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();
        await host.ReceiptAsync(WmsTestHost.D(1), WmsTestHost.L(host.ProductOne, 20m, 100m));

        var draftId = await host.CreateDraftAsync(DocumentType.Sale, WmsTestHost.D(2), host.WarehouseMain,
            WmsTestHost.L(host.ProductOne, 1m, 100m, marketplace: Marketplace.Ozon, externalOrderId: "ORD-X"));

        var edit = await host.Documents.SaveDraftAsync(DocumentType.Sale, draftId, new DocumentInput
        {
            DocDate = WmsTestHost.D(2),
            WarehouseId = host.WarehouseMain,
            Lines =
            {
                WmsTestHost.L(host.ProductOne, 2m, 110m, marketplace: Marketplace.Ozon, externalOrderId: "ORD-X")
            }
        });
        Assert.True(edit.IsSuccess, edit.Error);

        var post = await host.Posting.PostAsync(DocumentType.Sale, draftId);
        Assert.True(post.IsSuccess, post.Error);
        var details = await host.Queries.GetDetailsAsync(DocumentType.Sale, draftId);
        Assert.NotNull(details);
        Assert.Equal(220m, details.TotalAmount);
        Assert.Single(details.Movements); // одна строка — одно движение
    }

    [Fact]
    public async Task Catalogs_EnforceUniqueness_And_ValidateReferences()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        var duplicateUnit = await host.Catalog.SaveUnitAsync(new UnitInput
        {
            OkeiCode = "796", Name = "Другая штука", ShortName = "шт2"
        });
        Assert.False(duplicateUnit.IsSuccess);
        Assert.Contains("ОКЕИ", duplicateUnit.Error);

        var duplicateWarehouse = await host.Catalog.SaveWarehouseAsync(new WarehouseInput
        {
            Code = "MAIN", Name = "Дубль", Kind = WarehouseKind.Own
        });
        Assert.False(duplicateWarehouse.IsSuccess);
        Assert.Contains("MAIN", duplicateWarehouse.Error);

        var duplicateProduct = await host.Catalog.SaveProductAsync(new ProductInput
        {
            Sku = "SKU-001", Name = "Дубль", UnitId = host.UnitSh, VatRate = 20
        });
        Assert.False(duplicateProduct.IsSuccess);
        Assert.Contains("SKU-001", duplicateProduct.Error);

        var badUnit = await host.Catalog.SaveProductAsync(new ProductInput
        {
            Sku = "SKU-999", Name = "Без единицы", UnitId = 9999, VatRate = 20
        });
        Assert.False(badUnit.IsSuccess);
        Assert.Contains("единицу", badUnit.Error, StringComparison.OrdinalIgnoreCase);

        var badVat = await host.Catalog.SaveProductAsync(new ProductInput
        {
            Sku = "SKU-998", Name = "НДС", UnitId = host.UnitSh, VatRate = 150
        });
        Assert.False(badVat.IsSuccess);
        Assert.Contains("НДС", badVat.Error);

        var sku1 = await host.Catalog.SaveMarketplaceSkuAsync(new MarketplaceSkuInput
        {
            ProductId = host.ProductOne, Marketplace = Marketplace.Ozon, ExternalSku = "OZ-1"
        });
        Assert.True(sku1.IsSuccess, sku1.Error);

        var duplicateSku = await host.Catalog.SaveMarketplaceSkuAsync(new MarketplaceSkuInput
        {
            ProductId = host.ProductTwo, Marketplace = Marketplace.Ozon, ExternalSku = "OZ-1"
        });
        Assert.False(duplicateSku.IsSuccess);
        Assert.Contains("OZ-1", duplicateSku.Error);

        // Тот же внешний артикул на другой площадке допустим.
        var otherPlatform = await host.Catalog.SaveMarketplaceSkuAsync(new MarketplaceSkuInput
        {
            ProductId = host.ProductTwo, Marketplace = Marketplace.Wildberries, ExternalSku = "OZ-1"
        });
        Assert.True(otherPlatform.IsSuccess, otherPlatform.Error);

        // Один товар может иметь несколько внешних SKU на разных площадках.
        var secondForSameProduct = await host.Catalog.SaveMarketplaceSkuAsync(new MarketplaceSkuInput
        {
            ProductId = host.ProductOne, Marketplace = Marketplace.Wildberries, ExternalSku = "WB-1"
        });
        Assert.True(secondForSameProduct.IsSuccess, secondForSameProduct.Error);
    }

    [Fact]
    public async Task WriteOff_RequiresValidReason()
    {
        await using var host = new WmsTestHost();
        await host.InitializeAsync();

        var input = new DocumentInput
        {
            DocDate = WmsTestHost.D(1),
            WarehouseId = host.WarehouseMain,
            WriteOffReason = null,
            Lines = { WmsTestHost.L(host.ProductOne, 1m) }
        };
        var result = await host.Documents.SaveDraftAsync(DocumentType.WriteOff, null, input);
        Assert.False(result.IsSuccess);
        Assert.Contains("причину", result.Error, StringComparison.OrdinalIgnoreCase);

        var emptyLines = await host.Documents.SaveDraftAsync(DocumentType.Receipt, null, new DocumentInput
        {
            DocDate = WmsTestHost.D(1),
            WarehouseId = host.WarehouseMain
        });
        Assert.False(emptyLines.IsSuccess);
        Assert.Contains("хотя бы одну строку", emptyLines.Error);
    }
}
