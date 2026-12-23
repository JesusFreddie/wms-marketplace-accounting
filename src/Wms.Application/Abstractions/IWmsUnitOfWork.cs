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
    IProductSearchRepository ProductSearch { get; }
    IReceiptRepository Receipts { get; }
    ISaleRepository Sales { get; }
    IIssueRepository Issues { get; }
    ICapitalizationRepository Capitalizations { get; }
    IWriteOffRepository WriteOffs { get; }
    ITransferRepository Transfers { get; }
    IStockMovementRepository Movements { get; }
    ILotRepository Lots { get; }
    ILotConsumptionRepository LotConsumptions { get; }
    ITransitItemRepository TransitItems { get; }
    IExpenseKindRepository ExpenseKinds { get; }
    IExpenseEntryRepository Expenses { get; }

    Task<int> SaveChangesAsync(CancellationToken ct = default);
    Task<IUnitOfWorkTransaction> BeginTransactionAsync(CancellationToken ct = default);
}

public interface IUnitOfWorkTransaction : IAsyncDisposable
{
    Task CommitAsync(CancellationToken ct = default);
    Task RollbackAsync(CancellationToken ct = default);
}
