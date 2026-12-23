using Wms.Domain.Entities;
using Wms.Domain.Enums;

namespace Wms.Application.Abstractions;

public interface IWmsUnitOfWorkFactory
{
    IWmsUnitOfWork Create();
}

/// <summary>Единица работы: набор репозиториев поверх одного контекста хранения.</summary>
public interface IWmsUnitOfWork : IAsyncDisposable
{
    IUnitRepository Units { get; }
    IWarehouseRepository Warehouses { get; }
    IProductRepository Products { get; }
    IMarketplaceSkuRepository MarketplaceSkus { get; }
    IReceiptRepository Receipts { get; }
    ISaleRepository Sales { get; }
    IIssueRepository Issues { get; }
    ICapitalizationRepository Capitalizations { get; }
    IWriteOffRepository WriteOffs { get; }
    IStockMovementRepository Movements { get; }
    ILotRepository Lots { get; }
    ILotConsumptionRepository LotConsumptions { get; }

    Task<int> SaveChangesAsync(CancellationToken ct = default);
    Task<IUnitOfWorkTransaction> BeginTransactionAsync(CancellationToken ct = default);
}

public interface IUnitOfWorkTransaction : IAsyncDisposable
{
    Task CommitAsync(CancellationToken ct = default);
    Task RollbackAsync(CancellationToken ct = default);
}
