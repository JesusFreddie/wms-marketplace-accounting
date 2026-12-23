using Wms.Application.Abstractions;
using Wms.Application.Models;

namespace Wms.Application.Services;

/// <summary>Поиск товаров для панели выбора.</summary>
public interface IProductSearchService
{
    Task<ProductSearchResult> SearchAsync(ProductSearchQuery query, CancellationToken ct = default);
}

public sealed class ProductSearchService : IProductSearchService
{
    public const int DefaultTake = 50;
    public const int MaxTake = 200;

    private readonly IWmsUnitOfWorkFactory _uowFactory;

    public ProductSearchService(IWmsUnitOfWorkFactory uowFactory)
    {
        _uowFactory = uowFactory;
    }

    public async Task<ProductSearchResult> SearchAsync(ProductSearchQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var normalized = new ProductSearchQuery
        {
            Text = (query.Text ?? string.Empty).Trim(),
            WarehouseId = query.WarehouseId,
            OnlyInStock = query.OnlyInStock,
            IncludeInactive = query.IncludeInactive,
            UnitId = query.UnitId,
            Marketplace = query.Marketplace,
            Sort = query.Sort,
            Skip = Math.Max(0, query.Skip),
            Take = query.Take <= 0 ? DefaultTake : Math.Min(query.Take, MaxTake)
        };

        await using var uow = _uowFactory.Create();
        return await uow.ProductSearch.SearchAsync(normalized, ct);
    }
}
