using Wms.Application.Abstractions;
using Wms.Application.Common;
using Wms.Application.Models;
using Wms.Domain.Entities;
using Wms.Domain.Enums;

namespace Wms.Application.Services;

/// <summary>
/// Запросы страницы «В пути». Читает только регистр TransitItem и справочники;
/// StockMovement, партии и себестоимость здесь не участвуют.
/// </summary>
public sealed class TransitService
{
    private readonly IWmsUnitOfWorkFactory _uowFactory;
    private readonly IClock _clock;

    public TransitService(IWmsUnitOfWorkFactory uowFactory, IClock clock)
    {
        _uowFactory = uowFactory;
        _clock = clock;
    }

    public async Task<TransitPageData> GetPageAsync(
        TransitFilter? filter = null, CancellationToken ct = default)
    {
        filter ??= new TransitFilter();
        var today = DateOnly.FromDateTime(_clock.UtcNow.UtcDateTime);

        await using var uow = _uowFactory.Create();
        var products = (await uow.Products.GetAllAsync(ct)).ToDictionary(p => p.Id);
        var units = (await uow.Units.GetAllAsync(ct)).ToDictionary(u => u.Id);
        var warehouses = (await uow.Warehouses.GetAllAsync(ct)).ToDictionary(w => w.Id);

        var items = await uow.TransitItems.ListAsync(status: TransitStatus.InTransit, ct: ct);

        IEnumerable<TransitItem> filtered = items;
        if (filter.WarehouseId is int warehouseId)
            filtered = filtered.Where(i => i.WarehouseId == warehouseId);
        if (filter.ExpectedFrom is DateOnly from)
            filtered = filtered.Where(i => i.ExpectedDeliveryDate >= from);
        if (filter.ExpectedTo is DateOnly to)
            filtered = filtered.Where(i => i.ExpectedDeliveryDate <= to);
        if (filter.OnlyOverdue)
            filtered = filtered.Where(i => i.IsOverdue(today));

        var list = filtered.ToList();
        var data = new TransitPageData
        {
            ProductsCount = list.Select(i => i.ProductId).Distinct().Count(),
            TotalAmount = list.Sum(i => i.Amount),
            NearestExpectedDeliveryDate = list.Count == 0
                ? null
                : list.Min(i => i.ExpectedDeliveryDate),
            QuantityByUnit = ReportService.GroupQuantities(list.Select(i => ToQuantity(i, units)))
        };

        data.Rows = list
            .GroupBy(i => i.ProductId)
            .Select(g =>
            {
                var product = products.GetValueOrDefault(g.Key);
                var productWarehouses = g
                    .Select(i => i.WarehouseId)
                    .Distinct()
                    .OrderBy(id => id)
                    .ToList();
                var overdueItems = g.Count(i => i.IsOverdue(today));

                return new TransitProductRow
                {
                    ProductId = g.Key,
                    Sku = product?.Sku ?? $"#{g.Key}",
                    ProductName = product?.Name ?? $"Товар #{g.Key}",
                    WarehouseIds = productWarehouses,
                    WarehouseNames = productWarehouses
                        .Select(id => warehouses.GetValueOrDefault(id)?.Name ?? $"Склад #{id}")
                        .ToList(),
                    QuantityByUnit = ReportService.GroupQuantities(g.Select(i => ToQuantity(i, units))),
                    Amount = g.Sum(i => i.Amount),
                    NearestExpectedDeliveryDate = g.Min(i => i.ExpectedDeliveryDate),
                    DocumentsCount = g.Select(i => i.ReceiptId).Distinct().Count(),
                    IsOverdue = overdueItems > 0,
                    OverdueItemsCount = overdueItems
                };
            })
            .OrderByDescending(r => r.IsOverdue)
            .ThenBy(r => r.NearestExpectedDeliveryDate ?? DateOnly.MaxValue)
            .ThenBy(r => r.Sku)
            .ToList();

        data.OverdueCount = data.Rows.Count(r => r.IsOverdue);
        return data;
    }

    public async Task<TransitProductDetails?> GetProductDetailsAsync(
        int productId, CancellationToken ct = default)
    {
        var today = DateOnly.FromDateTime(_clock.UtcNow.UtcDateTime);

        await using var uow = _uowFactory.Create();
        var product = await uow.Products.GetByIdAsync(productId, ct);
        if (product is null)
            return null;

        var units = (await uow.Units.GetAllAsync(ct)).ToDictionary(u => u.Id);
        var warehouses = (await uow.Warehouses.GetAllAsync(ct)).ToDictionary(w => w.Id);
        var receipts = (await uow.Receipts.GetAllAsync(ct)).ToDictionary(r => r.Id);

        var allItems = await uow.TransitItems.ListAsync(productId: productId, ct: ct);
        var visible = allItems
            .Where(i => i.Status != TransitStatus.Cancelled)
            .Where(i => receipts.TryGetValue(i.ReceiptId, out var r) && r.Kind == ReceiptKind.InTransit)
            .ToList();

        var active = visible.Where(i => i.Status == TransitStatus.InTransit).ToList();

        var details = new TransitProductDetails
        {
            ProductId = product.Id,
            Sku = product.Sku,
            ProductName = product.Name,
            QuantityByUnit = ReportService.GroupQuantities(active.Select(i => ToQuantity(i, units))),
            TotalAmount = active.Sum(i => i.Amount),
            IsOverdue = active.Any(i => i.IsOverdue(today))
        };

        details.Documents = visible
            .Select(item =>
            {
                var receipt = receipts[item.ReceiptId];
                var unit = units.GetValueOrDefault(item.UnitId);
                return new TransitDocumentRow
                {
                    TransitItemId = item.Id,
                    ReceiptId = item.ReceiptId,
                    ReceiptNumber = receipt.Number,
                    DocDate = receipt.DocDate,
                    ExpectedDeliveryDate = item.ExpectedDeliveryDate,
                    WarehouseId = item.WarehouseId,
                    WarehouseName = warehouses.GetValueOrDefault(item.WarehouseId)?.Name ?? $"Склад #{item.WarehouseId}",
                    Quantity = item.Quantity,
                    UnitId = item.UnitId,
                    UnitShortName = unit?.ShortName ?? string.Empty,
                    Price = item.Price,
                    Amount = item.Amount,
                    Status = item.Status,
                    IsOverdue = item.IsOverdue(today),
                    ArrivedAt = item.ArrivedAt
                };
            })
            .OrderBy(d => d.ExpectedDeliveryDate)
            .ThenBy(d => d.DocDate)
            .ThenBy(d => d.ReceiptId)
            .ThenBy(d => d.TransitItemId)
            .ToList();

        return details;
    }

    private static QuantityByUnit ToQuantity(TransitItem item, IReadOnlyDictionary<int, Unit> units)
    {
        var unit = units.GetValueOrDefault(item.UnitId);
        return new QuantityByUnit
        {
            UnitId = item.UnitId,
            OkeiCode = unit?.OkeiCode ?? string.Empty,
            ShortName = unit?.ShortName ?? string.Empty,
            Quantity = item.Quantity
        };
    }
}
