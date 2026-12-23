using Wms.Application.Models;

namespace Wms.Web.Components.Shared;

public enum ProductPickerMode
{
    Single = 0,
    Multiple = 1
}

public sealed record ProductPickerRequest(
    ProductPickerMode Mode,
    int? WarehouseId,
    IReadOnlyCollection<int> ExistingProductIds);

public sealed record ProductPickerResult(IReadOnlyList<ProductSearchItem> Items);

/// <summary>
/// Состояние единственной панели выбора товара на уровне circuit:
/// страницы документа открывают её и ожидают результат асинхронно.
/// </summary>
public sealed class ProductPickerService
{
    private TaskCompletionSource<ProductPickerResult?>? _pending;

    public event Func<ProductPickerRequest, Task>? OpenRequested;

    public async Task<ProductPickerResult?> PickAsync(ProductPickerRequest request)
    {
        if (_pending is not null)
            return null;

        var tcs = new TaskCompletionSource<ProductPickerResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending = tcs;

        var handler = OpenRequested;
        if (handler is null)
        {
            _pending = null;
            return null;
        }

        try
        {
            await handler.Invoke(request);
        }
        catch
        {
            _pending = null;
            throw;
        }

        return await tcs.Task;
    }

    public void Complete(ProductPickerResult? result)
    {
        var pending = _pending;
        _pending = null;
        pending?.TrySetResult(result);
    }
}
