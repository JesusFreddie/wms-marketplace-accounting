using Wms.Application.Abstractions;
using Wms.Application.Models;
using Wms.Domain.Entities;
using Wms.Domain.Enums;

namespace Wms.Application.Services;

/// <summary>Запросы для списков и карточек документов.</summary>
public sealed class DocumentQueryService
{
    private readonly IWmsUnitOfWorkFactory _uowFactory;

    public DocumentQueryService(IWmsUnitOfWorkFactory uowFactory)
    {
        _uowFactory = uowFactory;
    }

    public async Task<List<DocumentSummary>> GetListAsync(DocumentType type, CancellationToken ct = default)
    {
        await using var uow = _uowFactory.Create();
        var warehouses = (await uow.Warehouses.GetAllAsync(ct)).ToDictionary(w => w.Id, w => w.Name);

        IEnumerable<IDocument> docs = type switch
        {
            DocumentType.Receipt => await uow.Receipts.GetAllAsync(ct),
            DocumentType.Sale => await uow.Sales.GetAllAsync(ct),
            DocumentType.Issue => await uow.Issues.GetAllAsync(ct),
            DocumentType.Capitalization => await uow.Capitalizations.GetAllAsync(ct),
            DocumentType.WriteOff => await uow.WriteOffs.GetAllAsync(ct),
            DocumentType.Transfer => await uow.Transfers.GetAllAsync(ct),
            _ => Enumerable.Empty<IDocument>()
        };

        return docs
            .OrderByDescending(d => d.DocDate)
            .ThenByDescending(d => d.Id)
            .Select(d =>
            {
                var lineCount = d switch
                {
                    Receipt r => r.Lines.Count,
                    Sale s => s.Lines.Count,
                    Issue i => i.Lines.Count,
                    Capitalization c => c.Lines.Count,
                    WriteOff w => w.Lines.Count,
                    Transfer t => t.Lines.Count,
                    _ => 0
                };

                var warehouseName = d is Transfer transfer
                    ? $"{warehouses.GetValueOrDefault(transfer.WarehouseFromId, $"Склад #{transfer.WarehouseFromId}")} → " +
                      $"{warehouses.GetValueOrDefault(transfer.WarehouseToId, $"Склад #{transfer.WarehouseToId}")}"
                    : warehouses.GetValueOrDefault(d.WarehouseId, $"Склад #{d.WarehouseId}");

                string? extra = null;
                if (d is WriteOff wo)
                    extra = wo.Reason.ToTitle();
                else if (d is Sale sale)
                {
                    var external = sale.Lines.Count(l => l.ExternalOrderId is not null);
                    if (external > 0)
                        extra = $"Заказов с площадок: {external}";
                }

                var receipt = d as Receipt;
                return new DocumentSummary
                {
                    Id = d.Id,
                    DocType = d.DocType,
                    Number = d.Number,
                    DocDate = d.DocDate,
                    WarehouseName = warehouseName,
                    Status = d.Status,
                    IsReversed = d.ReversedAt is not null,
                    TotalAmount = d.TotalAmount,
                    LinesCount = lineCount,
                    Comment = d.Comment,
                    Extra = extra,
                    CreatedAt = d.CreatedAt,
                    ReceiptKind = receipt?.Kind,
                    ExpectedDeliveryDate = receipt?.ExpectedDeliveryDate,
                    ArrivedAt = receipt?.ArrivedAt
                };
            })
            .ToList();
    }

    /// <summary>Живой поиск документов всех типов по номеру.</summary>
    public async Task<List<DocumentSummary>> SearchAsync(
        string? query, int limit = 10, CancellationToken ct = default)
    {
        var text = query?.Trim();
        if (string.IsNullOrEmpty(text) || limit <= 0)
            return new List<DocumentSummary>();

        var all = new List<DocumentSummary>();
        foreach (var type in Enum.GetValues<DocumentType>())
            all.AddRange(await GetListAsync(type, ct));

        return all
            .Where(d => d.Number.Contains(text, StringComparison.OrdinalIgnoreCase))
            .OrderBy(d => d.Number.Equals(text, StringComparison.OrdinalIgnoreCase) ? 0
                : d.Number.StartsWith(text, StringComparison.OrdinalIgnoreCase) ? 1 : 2)
            .ThenByDescending(d => d.DocDate)
            .ThenByDescending(d => d.Id)
            .Take(limit)
            .ToList();
    }

    public async Task<List<DocumentSummary>> GetRecentAsync(int limit, CancellationToken ct = default)
    {
        var all = new List<DocumentSummary>();
        foreach (var type in new[]
                 {
                     DocumentType.Sale,
                     DocumentType.Receipt,
                     DocumentType.WriteOff,
                     DocumentType.Capitalization,
                     DocumentType.Issue,
                     DocumentType.Transfer
                 })
        {
            all.AddRange(await GetListAsync(type, ct));
        }

        return all
            .OrderByDescending(d => d.CreatedAt)
            .ThenByDescending(d => d.Id)
            .Take(limit)
            .ToList();
    }

    public async Task<DocumentDetails?> GetDetailsAsync(
        DocumentType type, int id, CancellationToken ct = default)
    {
        await using var uow = _uowFactory.Create();

        IDocument? doc;
        var lineEntries = new List<LineEntry>();

        switch (type)
        {
            case DocumentType.Receipt:
            {
                var receipt = await uow.Receipts.GetByIdAsync(id, ct);
                doc = receipt;
                if (receipt is not null)
                {
                    lineEntries.AddRange(receipt.Lines.OrderBy(l => l.Id)
                        .Select(l => new LineEntry(l, false, null, null)));
                }
                break;
            }
            case DocumentType.Sale:
            {
                var sale = await uow.Sales.GetByIdAsync(id, ct);
                doc = sale;
                if (sale is not null)
                {
                    lineEntries.AddRange(sale.Lines.OrderBy(l => l.Id)
                        .Select(l => new LineEntry(l, false, l.Marketplace, l.ExternalOrderId)));
                }
                break;
            }
            case DocumentType.Issue:
            {
                var issue = await uow.Issues.GetByIdAsync(id, ct);
                doc = issue;
                if (issue is not null)
                {
                    lineEntries.AddRange(issue.Lines.OrderBy(l => l.Id)
                        .Select(l => new LineEntry(l, false, null, null)));
                }
                break;
            }
            case DocumentType.Capitalization:
            {
                var cap = await uow.Capitalizations.GetByIdAsync(id, ct);
                doc = cap;
                if (cap is not null)
                {
                    lineEntries.AddRange(cap.Lines.OrderBy(l => l.Id)
                        .Select(l => new LineEntry(l, l.ReturnToOriginalLot, null, null)));
                }
                break;
            }
            case DocumentType.WriteOff:
            {
                var writeOff = await uow.WriteOffs.GetByIdAsync(id, ct);
                doc = writeOff;
                if (writeOff is not null)
                {
                    lineEntries.AddRange(writeOff.Lines.OrderBy(l => l.Id)
                        .Select(l => new LineEntry(l, false, null, null)));
                }
                break;
            }
            case DocumentType.Transfer:
            {
                var transfer = await uow.Transfers.GetByIdAsync(id, ct);
                doc = transfer;
                if (transfer is not null)
                {
                    lineEntries.AddRange(transfer.Lines.OrderBy(l => l.Id)
                        .Select(l => new LineEntry(l, false, null, null)));
                }
                break;
            }
            default:
                return null;
        }

        if (doc is null)
            return null;

        var warehouses = (await uow.Warehouses.GetAllAsync(ct)).ToDictionary(w => w.Id);
        var products = (await uow.Products.GetAllAsync(ct)).ToDictionary(p => p.Id);
        var units = (await uow.Units.GetAllAsync(ct)).ToDictionary(u => u.Id);
        var allLots = await uow.Lots.GetAllAsync(ct);
        var lots = allLots.ToDictionary(l => l.Id);
        var lotNumbers = allLots
            .OrderBy(l => l.DocDate)
            .ThenBy(l => l.Id)
            .Select((lot, index) => (lot.Id, Number: index + 1))
            .ToDictionary(x => x.Id, x => x.Number);
        int LotNumber(int lotId) => lotNumbers.TryGetValue(lotId, out var number) ? number : lotId;
        var movements = await uow.Movements.ListByDocumentAsync(type, id, ct);
        var transitItems = type == DocumentType.Receipt
            ? await uow.TransitItems.ListByReceiptAsync(id, ct)
            : new List<TransitItem>();
        var transitByLine = transitItems.ToDictionary(t => t.ReceiptLineId);

        var warehouse = warehouses.GetValueOrDefault(doc.WarehouseId);
        var warehouseName = warehouse?.Name ?? $"Склад #{doc.WarehouseId}";

        var details = new DocumentDetails
        {
            Id = doc.Id,
            Number = doc.Number,
            DocType = doc.DocType,
            DocDate = doc.DocDate,
            WarehouseId = doc.WarehouseId,
            WarehouseCode = warehouse?.Code ?? string.Empty,
            WarehouseName = warehouseName,
            Status = doc.Status,
            Comment = doc.Comment,
            CreatedAt = doc.CreatedAt,
            PostedAt = doc.PostedAt,
            ReversedAt = doc.ReversedAt,
            WriteOffReason = doc is WriteOff wo ? wo.Reason : null,
            Marketplace = doc is Sale saleDoc ? saleDoc.Marketplace : null,
            ExternalOrderId = doc is Sale saleDocForOrder ? saleDocForOrder.ExternalOrderId : null,
            CommissionAmount = doc is Sale saleDocForCommission ? saleDocForCommission.CommissionAmount : null,
            LogisticsAmount = doc is Sale saleDocForLogistics ? saleDocForLogistics.LogisticsAmount : null,
            TotalAmount = doc.TotalAmount,
            ReceiptKind = doc is Receipt receiptDoc ? receiptDoc.Kind : null,
            ExpectedDeliveryDate = doc is Receipt receiptForDate ? receiptForDate.ExpectedDeliveryDate : null,
            ArrivedAt = doc is Receipt receiptArrived ? receiptArrived.ArrivedAt : null
        };

        foreach (var transit in transitItems.OrderBy(t => t.Id))
        {
            products.TryGetValue(transit.ProductId, out var transitProduct);
            units.TryGetValue(transit.UnitId, out var transitUnit);
            details.TransitItems.Add(new TransitItemView
            {
                Id = transit.Id,
                ReceiptLineId = transit.ReceiptLineId,
                ProductId = transit.ProductId,
                Sku = transitProduct?.Sku ?? $"#{transit.ProductId}",
                ProductName = transitProduct?.Name ?? $"Товар #{transit.ProductId}",
                UnitId = transit.UnitId,
                UnitShortName = transitUnit?.ShortName ?? string.Empty,
                DocDate = transit.DocDate,
                ExpectedDeliveryDate = transit.ExpectedDeliveryDate,
                Quantity = transit.Quantity,
                Price = transit.Price,
                Amount = transit.Amount,
                Status = transit.Status,
                ArrivedAt = transit.ArrivedAt
            });
        }

        if (doc is Transfer transferDoc)
        {
            var toWarehouse = warehouses.GetValueOrDefault(transferDoc.WarehouseToId);
            details.WarehouseToId = transferDoc.WarehouseToId;
            details.WarehouseToCode = toWarehouse?.Code ?? string.Empty;
            details.WarehouseToName = toWarehouse?.Name ?? $"Склад #{transferDoc.WarehouseToId}";
        }

        var lineNo = 0;
        foreach (var entry in lineEntries)
        {
            lineNo++;
            var line = entry.Line;
            products.TryGetValue(line.ProductId, out var product);
            units.TryGetValue(product?.UnitId ?? line.UnitId, out var unit);

            var view = new DocumentLineView
            {
                LineNo = lineNo,
                LineId = line.Id,
                ProductId = line.ProductId,
                Sku = product?.Sku ?? $"#{line.ProductId}",
                ProductName = product?.Name ?? $"Товар #{line.ProductId}",
                UnitShortName = unit?.ShortName ?? string.Empty,
                Quantity = line.Quantity,
                ConversionFactor = line.ConversionFactor,
                Price = line.Price,
                Amount = line.Amount,
                LotId = line.LotId,
                Marketplace = entry.Marketplace,
                ExternalOrderId = entry.ExternalOrderId,
                ReturnToOriginalLot = entry.ReturnToOriginalLot,
                TransitStatus = transitByLine.TryGetValue(line.Id, out var transitLine) ? transitLine.Status : null,
                ExpectedDeliveryDate = transitByLine.TryGetValue(line.Id, out var transitLineForDate)
                    ? transitLineForDate.ExpectedDeliveryDate
                    : null
            };

            if (line.LotId is int lotId && lots.TryGetValue(lotId, out var lot))
            {
                view.LotNumber = LotNumber(lotId);
                view.LotDocDate = lot.DocDate;
                view.LotUnitCost = lot.UnitCost;
            }

            foreach (var movement in movements.Where(m => m.DocLineId == line.Id).OrderBy(m => m.Id))
            {
                foreach (var c in movement.Consumptions)
                {
                    lots.TryGetValue(c.LotId, out var consumedLot);
                    view.Allocations.Add(new AllocationView
                    {
                        MovementId = movement.Id,
                        LotId = c.LotId,
                        LotNumber = LotNumber(c.LotId),
                        LotDocDate = consumedLot?.DocDate ?? default,
                        Quantity = c.Quantity,
                        UnitCost = c.UnitCost,
                        Amount = c.Amount,
                        IsReversal = movement.IsReversal
                    });
                }
            }

            details.Lines.Add(view);
        }

        foreach (var m in movements.OrderBy(m => m.Id))
        {
            products.TryGetValue(m.ProductId, out var product);
            units.TryGetValue(product?.UnitId ?? 0, out var unit);
            details.Movements.Add(new DocumentMovementView
            {
                Id = m.Id,
                DocLineId = m.DocLineId,
                DocDate = m.DocDate,
                WarehouseName = warehouses.GetValueOrDefault(m.WarehouseId)?.Name ?? $"Склад #{m.WarehouseId}",
                ProductName = product?.Name ?? $"Товар #{m.ProductId}",
                Sku = product?.Sku ?? string.Empty,
                UnitShortName = unit?.ShortName ?? string.Empty,
                LotId = m.LotId,
                LotNumber = m.LotId is int movementLotId ? LotNumber(movementLotId) : null,
                Quantity = m.Quantity,
                Amount = m.Amount,
                CreatedAt = m.CreatedAt,
                ReversalOfMovementId = m.ReversalOfMovementId,
                Allocations = m.Consumptions
                    .OrderBy(c => c.Id)
                    .Select(c =>
                    {
                        lots.TryGetValue(c.LotId, out var allocatedLot);
                        return new MovementLotAllocation
                        {
                            LotId = c.LotId,
                            LotNumber = LotNumber(c.LotId),
                            LotDocDate = allocatedLot?.DocDate ?? default,
                            Quantity = c.Quantity,
                            UnitCost = c.UnitCost,
                            Amount = c.Amount,
                            IsReversal = m.IsReversal
                        };
                    })
                    .ToList()
            });
        }

        return details;
    }

    private sealed record LineEntry(
        IDocumentLine Line,
        bool ReturnToOriginalLot,
        Marketplace? Marketplace,
        string? ExternalOrderId);
}
