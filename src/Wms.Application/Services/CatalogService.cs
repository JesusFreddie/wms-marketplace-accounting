using Wms.Application.Abstractions;
using Wms.Application.Common;
using Wms.Application.Models;
using Wms.Domain.Entities;
using Wms.Domain.Enums;
using Wms.Domain.Rules;

namespace Wms.Application.Services;

/// <summary>Сервис справочников: единицы, склады, товары, внешние SKU маркетплейсов.</summary>
public sealed class CatalogService
{
    private readonly IWmsUnitOfWorkFactory _uowFactory;

    public CatalogService(IWmsUnitOfWorkFactory uowFactory)
    {
        _uowFactory = uowFactory;
    }

    public async Task<List<Unit>> GetUnitsAsync(CancellationToken ct = default)
    {
        await using var uow = _uowFactory.Create();
        return await uow.Units.GetAllAsync(ct);
    }

    public async Task<List<Warehouse>> GetWarehousesAsync(CancellationToken ct = default)
    {
        await using var uow = _uowFactory.Create();
        return await uow.Warehouses.GetAllAsync(ct);
    }

    public async Task<List<Product>> GetProductsAsync(CancellationToken ct = default)
    {
        await using var uow = _uowFactory.Create();
        return await uow.Products.GetAllAsync(ct);
    }

    public async Task<List<MarketplaceSku>> GetMarketplaceSkusAsync(CancellationToken ct = default)
    {
        await using var uow = _uowFactory.Create();
        return await uow.MarketplaceSkus.GetAllAsync(ct);
    }

    public async Task<Result<int>> SaveUnitAsync(UnitInput input, CancellationToken ct = default)
    {
        try
        {
            var code = (input.OkeiCode ?? string.Empty).Trim();
            var name = (input.Name ?? string.Empty).Trim();
            var shortName = (input.ShortName ?? string.Empty).Trim();

            if (code.Length == 0) throw new DomainException("Укажите код ОКЕИ.");
            if (code.Length > 16) throw new DomainException("Код ОКЕИ не должен превышать 16 символов.");
            if (name.Length == 0) throw new DomainException("Укажите наименование единицы.");
            if (shortName.Length == 0) throw new DomainException("Укажите краткое обозначение единицы.");

            await using var uow = _uowFactory.Create();
            if (await uow.Units.IsOkeiCodeTakenAsync(code, input.Id, ct))
                throw new DomainException($"Единица с кодом ОКЕИ «{code}» уже существует.");

            Unit entity;
            if (input.Id is int id)
            {
                entity = await uow.Units.GetByIdAsync(id, ct)
                         ?? throw new DomainException("Единица не найдена.");
            }
            else
            {
                entity = new Unit();
                uow.Units.Add(entity);
            }

            entity.OkeiCode = code;
            entity.Name = name;
            entity.ShortName = shortName;
            entity.AllowsFractional = input.AllowsFractional;

            await uow.SaveChangesAsync(ct);
            return Result<int>.Ok(entity.Id);
        }
        catch (DomainException ex)
        {
            return Result<int>.Fail(ex.Message);
        }
    }

    public async Task<Result<int>> SaveWarehouseAsync(WarehouseInput input, CancellationToken ct = default)
    {
        try
        {
            var code = (input.Code ?? string.Empty).Trim();
            var name = (input.Name ?? string.Empty).Trim();
            if (code.Length == 0) throw new DomainException("Укажите код склада.");
            if (name.Length == 0) throw new DomainException("Укажите наименование склада.");
            if (!Enum.IsDefined(typeof(WarehouseKind), input.Kind)) throw new DomainException("Некорректный тип склада.");

            await using var uow = _uowFactory.Create();
            if (await uow.Warehouses.IsCodeTakenAsync(code, input.Id, ct))
                throw new DomainException($"Склад с кодом «{code}» уже существует.");

            Warehouse entity;
            if (input.Id is int id)
            {
                entity = await uow.Warehouses.GetByIdAsync(id, ct)
                         ?? throw new DomainException("Склад не найден.");
            }
            else
            {
                entity = new Warehouse();
                uow.Warehouses.Add(entity);
            }

            entity.Code = code;
            entity.Name = name;
            entity.Kind = input.Kind;
            entity.IsActive = input.IsActive;

            await uow.SaveChangesAsync(ct);
            return Result<int>.Ok(entity.Id);
        }
        catch (DomainException ex)
        {
            return Result<int>.Fail(ex.Message);
        }
    }

    public async Task<Result<int>> SaveProductAsync(ProductInput input, CancellationToken ct = default)
    {
        try
        {
            var sku = (input.Sku ?? string.Empty).Trim();
            var name = (input.Name ?? string.Empty).Trim();
            var barcode = string.IsNullOrWhiteSpace(input.Barcode) ? null : input.Barcode.Trim();
            if (sku.Length == 0) throw new DomainException("Укажите внутренний артикул (SKU).");
            if (name.Length == 0) throw new DomainException("Укажите наименование товара.");
            if (barcode is { Length: > 64 }) throw new DomainException("Штрихкод не должен превышать 64 символа.");
            if (input.VatRate < 0 || input.VatRate > 100)
                throw new DomainException("Ставка НДС должна быть в диапазоне от 0 до 100 %.");

            await using var uow = _uowFactory.Create();
            var unit = await uow.Units.GetByIdAsync(input.UnitId, ct)
                       ?? throw new DomainException("Выберите единицу измерения.");
            if (await uow.Products.IsSkuTakenAsync(sku, input.Id, ct))
                throw new DomainException($"Товар с артикулом «{sku}» уже существует.");
            if (barcode is not null && await uow.Products.IsBarcodeTakenAsync(barcode, input.Id, ct))
                throw new DomainException(
                    $"Штрихкод «{barcode}» уже используется другим товаром. Укажите другой штрихкод.");

            Product entity;
            if (input.Id is int id)
            {
                entity = await uow.Products.GetByIdAsync(id, ct)
                         ?? throw new DomainException("Товар не найден.");
            }
            else
            {
                entity = new Product();
                uow.Products.Add(entity);
            }

            entity.Sku = sku;
            entity.Name = name;
            entity.Barcode = barcode;
            entity.UnitId = unit.Id;
            entity.VatRate = input.VatRate;
            entity.IsActive = input.IsActive;
            await RebuildSearchTextAsync(uow, entity, null, ct);

            await uow.SaveChangesAsync(ct);
            return Result<int>.Ok(entity.Id);
        }
        catch (DomainException ex)
        {
            return Result<int>.Fail(ex.Message);
        }
    }

    public async Task<Result<int>> SaveMarketplaceSkuAsync(MarketplaceSkuInput input, CancellationToken ct = default)
    {
        try
        {
            var externalSku = (input.ExternalSku ?? string.Empty).Trim();
            if (externalSku.Length == 0) throw new DomainException("Укажите внешний артикул площадки.");
            if (!Enum.IsDefined(typeof(Marketplace), input.Marketplace))
                throw new DomainException("Некорректная площадка.");

            await using var uow = _uowFactory.Create();
            _ = await uow.Products.GetByIdAsync(input.ProductId, ct)
                ?? throw new DomainException("Выберите товар.");

            if (await uow.MarketplaceSkus.IsExternalSkuTakenAsync(input.Marketplace, externalSku, input.Id, ct))
            {
                throw new DomainException(
                    $"Для площадки «{input.Marketplace.ToTitle()}» внешний артикул «{externalSku}» уже привязан.");
            }

            MarketplaceSku entity;
            if (input.Id is int id)
            {
                entity = await uow.MarketplaceSkus.GetByIdAsync(id, ct)
                         ?? throw new DomainException("Привязка SKU не найдена.");
            }
            else
            {
                entity = new MarketplaceSku();
                uow.MarketplaceSkus.Add(entity);
            }

            entity.ProductId = input.ProductId;
            entity.Marketplace = input.Marketplace;
            entity.ExternalSku = externalSku;

            var product = await uow.Products.GetByIdAsync(entity.ProductId, ct);
            if (product is not null)
                await RebuildSearchTextAsync(uow, product, entity, ct);

            await uow.SaveChangesAsync(ct);
            return Result<int>.Ok(entity.Id);
        }
        catch (DomainException ex)
        {
            return Result<int>.Fail(ex.Message);
        }
    }

    private static async Task RebuildSearchTextAsync(
        IWmsUnitOfWork uow, Product product, MarketplaceSku? pendingSku, CancellationToken ct)
    {
        var external = new List<string>();
        if (product.Id != 0)
        {
            var existing = await uow.MarketplaceSkus.ListByProductAsync(product.Id, ct);
            foreach (var sku in existing)
            {
                if (pendingSku is not null && sku.Id == pendingSku.Id)
                    continue;
                external.Add(sku.ExternalSku);
            }
        }

        if (pendingSku is not null && !string.IsNullOrWhiteSpace(pendingSku.ExternalSku))
            external.Add(pendingSku.ExternalSku);

        product.SearchText = ProductSearchText.Build(product.Sku, product.Name, product.Barcode, external);
    }
}
