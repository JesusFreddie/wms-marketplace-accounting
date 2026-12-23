using Wms.Application.Abstractions;
using Wms.Application.Common;
using Wms.Application.Models;
using Wms.Domain.Entities;
using Wms.Domain.Enums;
using Wms.Domain.Rules;
using Wms.Domain.Services;

namespace Wms.Application.Services;

/// <summary>Создание, редактирование и удаление черновиков документов. Проведение — в DocumentPostingService.</summary>
public sealed class DocumentService
{
    private readonly IWmsUnitOfWorkFactory _uowFactory;
    private readonly IClock _clock;

    public DocumentService(IWmsUnitOfWorkFactory uowFactory, IClock clock)
    {
        _uowFactory = uowFactory;
        _clock = clock;
    }

    private sealed record NormalizedLine(
        Product Product,
        Unit Unit,
        decimal Quantity,
        decimal ConversionFactor,
        decimal Price,
        decimal Amount,
        int? LotId,
        Marketplace? Marketplace,
        string? ExternalOrderId,
        bool ReturnToOriginalLot);

    public async Task<Result<int>> SaveDraftAsync(
        DocumentType type,
        int? id,
        DocumentInput input,
        CancellationToken ct = default)
    {
        try
        {
            if (!Enum.IsDefined(typeof(DocumentType), type))
                throw new DomainException("Неизвестный тип документа.");
            if (input is null)
                throw new DomainException("Не переданы данные документа.");
            if (input.DocDate == default)
                throw new DomainException("Укажите дату документа.");
            if (input.Lines is null || input.Lines.Count == 0)
                throw new DomainException("Добавьте хотя бы одну строку документа.");

            var comment = string.IsNullOrWhiteSpace(input.Comment) ? null : input.Comment.Trim();
            if (comment is { Length: > 1000 })
                throw new DomainException("Комментарий не должен превышать 1000 символов.");

            await using var uow = _uowFactory.Create();
            await using var tx = await uow.BeginTransactionAsync(ct);

            _ = await uow.Warehouses.GetByIdAsync(input.WarehouseId, ct)
                ?? throw new DomainException("Выберите склад.");

            if (type == DocumentType.Transfer)
            {
                if (input.WarehouseToId is not int warehouseToId)
                    throw new DomainException("Выберите склад-получатель.");
                if (warehouseToId == input.WarehouseId)
                    throw new DomainException("Склад-источник и склад-получатель должны различаться.");
                _ = await uow.Warehouses.GetByIdAsync(warehouseToId, ct)
                    ?? throw new DomainException("Склад-получатель не найден.");
            }

            if (type == DocumentType.WriteOff &&
                (input.WriteOffReason is null || !Enum.IsDefined(typeof(WriteOffReason), input.WriteOffReason.Value)))
            {
                throw new DomainException("Укажите причину списания.");
            }

            if (type == DocumentType.Sale)
            {
                if (input.CommissionAmount is < 0m)
                    throw new DomainException("Комиссия не может быть отрицательной.");
                if (input.LogisticsAmount is < 0m)
                    throw new DomainException("Логистика не может быть отрицательной.");
                if (input.Marketplace is Marketplace headerMp && !Enum.IsDefined(typeof(Marketplace), headerMp))
                    throw new DomainException("Некорректная площадка.");
                if (input.ExternalOrderId is { Length: > 100 })
                    throw new DomainException("Внешний номер заказа не должен превышать 100 символов.");
                if (!string.IsNullOrWhiteSpace(input.ExternalOrderId) && input.Marketplace is null)
                    throw new DomainException("Выберите площадку для внешнего номера заказа.");
            }

            if (type == DocumentType.Receipt)
            {
                if (!Enum.IsDefined(typeof(ReceiptKind), input.Kind))
                    throw new DomainException("Некорректный тип прихода.");
                if (input.Kind == ReceiptKind.InTransit)
                {
                    if (input.ExpectedDeliveryDate is not DateOnly expected)
                        throw new DomainException("Укажите дату поставки для прихода в пути.");
                    if (expected < input.DocDate)
                        throw new DomainException("Дата поставки не может быть раньше даты документа.");
                }
            }

            var products = (await uow.Products.GetAllAsync(ct)).ToDictionary(x => x.Id);
            var units = (await uow.Units.GetAllAsync(ct)).ToDictionary(x => x.Id);
            var lots = (await uow.Lots.GetAllAsync(ct)).ToDictionary(x => x.Id);

            var lines = NormalizeLines(type, input, input.WarehouseId, products, units, lots);

            // Идемпотентность импорта продаж: пара (площадка, внешний заказ) уникальна.
            if (type == DocumentType.Sale)
            {
                var headerOrder = string.IsNullOrWhiteSpace(input.ExternalOrderId) ? null : input.ExternalOrderId.Trim();
                if (headerOrder is not null && input.Marketplace is Marketplace headerMp)
                {
                    var otherSales = await uow.Sales.GetAllAsync(ct);
                    if (otherSales.Any(x =>
                            x.Id != id &&
                            x.Marketplace == headerMp &&
                            string.Equals(x.ExternalOrderId, headerOrder, StringComparison.OrdinalIgnoreCase)))
                    {
                        throw new DomainException(
                            $"Заказ {headerMp.ToTitle()} №{headerOrder} уже зарегистрирован в системе (идемпотентность импорта).");
                    }
                }

                var keys = new HashSet<(Marketplace, string)>();
                foreach (var line in lines)
                {
                    if (line.Marketplace is null || line.ExternalOrderId is null)
                        continue;

                    var key = (line.Marketplace.Value, line.ExternalOrderId);
                    if (!keys.Add(key))
                    {
                        throw new DomainException(
                            $"Заказ {line.Marketplace.Value.ToTitle()} №{line.ExternalOrderId} указан в документе более одного раза.");
                    }

                    if (await uow.Sales.IsExternalOrderTakenAsync(key.Item1, key.Item2, id, ct))
                    {
                        throw new DomainException(
                            $"Заказ {key.Item1.ToTitle()} №{key.Item2} уже зарегистрирован в системе (идемпотентность импорта).");
                    }
                }
            }

            var now = _clock.UtcNow;
            IDocument savedDocument;

            switch (type)
            {
                case DocumentType.Receipt:
                {
                    Receipt doc;
                    if (id is int docId)
                    {
                        doc = await uow.Receipts.GetByIdAsync(docId, ct)
                              ?? throw new DomainException("Приход не найден.");
                        EnsureDraft(doc);
                        await ClearLinesAsync(uow, doc.Lines, ct);
                        ApplyHeader(doc, input, comment);
                        ApplyReceiptFields(doc, input);
                    }
                    else
                    {
                        doc = new Receipt
                        {
                            Number = ResolveNumber(
                                await uow.Receipts.GetNumbersAsync(ct),
                                await uow.Receipts.IsNumberTakenAsync(input.Number ?? string.Empty, null, ct),
                                input.Number,
                                DocumentType.Receipt),
                            CreatedAt = now,
                            Status = DocumentStatus.Draft
                        };
                        ApplyHeader(doc, input, comment);
                        ApplyReceiptFields(doc, input);
                        uow.Receipts.Add(doc);
                    }

                    foreach (var l in lines)
                    {
                        doc.Lines.Add(new ReceiptLine
                        {
                            ProductId = l.Product.Id,
                            Quantity = l.Quantity,
                            UnitId = l.Unit.Id,
                            Price = l.Price,
                            Amount = l.Amount,
                            ConversionFactor = l.ConversionFactor,
                            LotId = l.LotId
                        });
                    }

                    savedDocument = doc;
                    break;
                }
                case DocumentType.Sale:
                {
                    Sale doc;
                    if (id is int docId)
                    {
                        doc = await uow.Sales.GetByIdAsync(docId, ct)
                              ?? throw new DomainException("Реализация не найдена.");
                        EnsureDraft(doc);
                        await ClearLinesAsync(uow, doc.Lines, ct);
                        ApplyHeader(doc, input, comment);
                        ApplySaleFields(doc, input);
                    }
                    else
                    {
                        doc = new Sale
                        {
                            Number = ResolveNumber(
                                await uow.Sales.GetNumbersAsync(ct),
                                await uow.Sales.IsNumberTakenAsync(input.Number ?? string.Empty, null, ct),
                                input.Number,
                                DocumentType.Sale),
                            CreatedAt = now,
                            Status = DocumentStatus.Draft
                        };
                        ApplyHeader(doc, input, comment);
                        ApplySaleFields(doc, input);
                        uow.Sales.Add(doc);
                    }

                    foreach (var l in lines)
                    {
                        doc.Lines.Add(new SaleLine
                        {
                            ProductId = l.Product.Id,
                            Quantity = l.Quantity,
                            UnitId = l.Unit.Id,
                            Price = l.Price,
                            Amount = l.Amount,
                            ConversionFactor = l.ConversionFactor,
                            LotId = l.LotId,
                            Marketplace = l.Marketplace,
                            ExternalOrderId = l.ExternalOrderId
                        });
                    }

                    savedDocument = doc;
                    break;
                }
                case DocumentType.Issue:
                {
                    Issue doc;
                    if (id is int docId)
                    {
                        doc = await uow.Issues.GetByIdAsync(docId, ct)
                              ?? throw new DomainException("Расход не найден.");
                        EnsureDraft(doc);
                        await ClearLinesAsync(uow, doc.Lines, ct);
                        ApplyHeader(doc, input, comment);
                    }
                    else
                    {
                        doc = new Issue
                        {
                            Number = ResolveNumber(
                                await uow.Issues.GetNumbersAsync(ct),
                                await uow.Issues.IsNumberTakenAsync(input.Number ?? string.Empty, null, ct),
                                input.Number,
                                DocumentType.Issue),
                            CreatedAt = now,
                            Status = DocumentStatus.Draft
                        };
                        ApplyHeader(doc, input, comment);
                        uow.Issues.Add(doc);
                    }

                    foreach (var l in lines)
                    {
                        doc.Lines.Add(new IssueLine
                        {
                            ProductId = l.Product.Id,
                            Quantity = l.Quantity,
                            UnitId = l.Unit.Id,
                            Price = l.Price,
                            Amount = l.Amount,
                            ConversionFactor = l.ConversionFactor,
                            LotId = l.LotId
                        });
                    }

                    savedDocument = doc;
                    break;
                }
                case DocumentType.Capitalization:
                {
                    Capitalization doc;
                    if (id is int docId)
                    {
                        doc = await uow.Capitalizations.GetByIdAsync(docId, ct)
                              ?? throw new DomainException("Оприходывание не найдено.");
                        EnsureDraft(doc);
                        await ClearLinesAsync(uow, doc.Lines, ct);
                        ApplyHeader(doc, input, comment);
                    }
                    else
                    {
                        doc = new Capitalization
                        {
                            Number = ResolveNumber(
                                await uow.Capitalizations.GetNumbersAsync(ct),
                                await uow.Capitalizations.IsNumberTakenAsync(input.Number ?? string.Empty, null, ct),
                                input.Number,
                                DocumentType.Capitalization),
                            CreatedAt = now,
                            Status = DocumentStatus.Draft
                        };
                        ApplyHeader(doc, input, comment);
                        uow.Capitalizations.Add(doc);
                    }

                    foreach (var l in lines)
                    {
                        doc.Lines.Add(new CapitalizationLine
                        {
                            ProductId = l.Product.Id,
                            Quantity = l.Quantity,
                            UnitId = l.Unit.Id,
                            Price = l.Price,
                            Amount = l.Amount,
                            ConversionFactor = l.ConversionFactor,
                            LotId = l.LotId,
                            ReturnToOriginalLot = l.ReturnToOriginalLot
                        });
                    }

                    savedDocument = doc;
                    break;
                }
                case DocumentType.WriteOff:
                {
                    WriteOff doc;
                    if (id is int docId)
                    {
                        doc = await uow.WriteOffs.GetByIdAsync(docId, ct)
                              ?? throw new DomainException("Списание не найдено.");
                        EnsureDraft(doc);
                        await ClearLinesAsync(uow, doc.Lines, ct);
                        ApplyHeader(doc, input, comment);
                    }
                    else
                    {
                        doc = new WriteOff
                        {
                            Number = ResolveNumber(
                                await uow.WriteOffs.GetNumbersAsync(ct),
                                await uow.WriteOffs.IsNumberTakenAsync(input.Number ?? string.Empty, null, ct),
                                input.Number,
                                DocumentType.WriteOff),
                            CreatedAt = now,
                            Status = DocumentStatus.Draft
                        };
                        ApplyHeader(doc, input, comment);
                        uow.WriteOffs.Add(doc);
                    }

                    doc.Reason = input.WriteOffReason!.Value;
                    foreach (var l in lines)
                    {
                        doc.Lines.Add(new WriteOffLine
                        {
                            ProductId = l.Product.Id,
                            Quantity = l.Quantity,
                            UnitId = l.Unit.Id,
                            Price = l.Price,
                            Amount = l.Amount,
                            ConversionFactor = l.ConversionFactor,
                            LotId = l.LotId
                        });
                    }

                    savedDocument = doc;
                    break;
                }
                case DocumentType.Transfer:
                {
                    Transfer doc;
                    var warehouseToId = input.WarehouseToId!.Value;
                    if (id is int docId)
                    {
                        doc = await uow.Transfers.GetByIdAsync(docId, ct)
                              ?? throw new DomainException("Перемещение не найдено.");
                        EnsureDraft(doc);
                        await ClearLinesAsync(uow, doc.Lines, ct);
                        ApplyHeader(doc, input, comment);
                        doc.WarehouseToId = warehouseToId;
                    }
                    else
                    {
                        doc = new Transfer
                        {
                            Number = ResolveNumber(
                                await uow.Transfers.GetNumbersAsync(ct),
                                await uow.Transfers.IsNumberTakenAsync(input.Number ?? string.Empty, null, ct),
                                input.Number,
                                DocumentType.Transfer),
                            CreatedAt = now,
                            Status = DocumentStatus.Draft
                        };
                        ApplyHeader(doc, input, comment);
                        doc.WarehouseToId = warehouseToId;
                        uow.Transfers.Add(doc);
                    }

                    foreach (var l in lines)
                    {
                        doc.Lines.Add(new TransferLine
                        {
                            ProductId = l.Product.Id,
                            Quantity = l.Quantity,
                            UnitId = l.Unit.Id,
                            Price = l.Price,
                            Amount = l.Amount,
                            ConversionFactor = l.ConversionFactor,
                            LotId = l.LotId
                        });
                    }

                    savedDocument = doc;
                    break;
                }
                default:
                    throw new DomainException("Неизвестный тип документа.");
            }

            await uow.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Result<int>.Ok(savedDocument.Id);
        }
        catch (DomainException ex)
        {
            return Result<int>.Fail(ex.Message);
        }
    }

    public async Task<Result<DocumentInput>> GetDraftAsync(
        DocumentType type, int id, CancellationToken ct = default)
    {
        try
        {
            await using var uow = _uowFactory.Create();
            DocumentInput input;

            switch (type)
            {
                case DocumentType.Receipt:
                {
                    var doc = await uow.Receipts.GetByIdAsync(id, ct)
                              ?? throw new DomainException("Приход не найден.");
                    EnsureDraft(doc);
                    input = new DocumentInput
                    {
                        Number = doc.Number,
                        DocDate = doc.DocDate,
                        WarehouseId = doc.WarehouseId,
                        Comment = doc.Comment,
                        Kind = doc.Kind,
                        ExpectedDeliveryDate = doc.ExpectedDeliveryDate,
                        Lines = doc.Lines.OrderBy(l => l.Id).Select(l => new DocumentLineInput
                        {
                            ProductId = l.ProductId,
                            Quantity = l.Quantity,
                            Price = l.Price,
                            ConversionFactor = l.ConversionFactor,
                            LotId = l.LotId
                        }).ToList()
                    };
                    break;
                }
                case DocumentType.Sale:
                {
                    var doc = await uow.Sales.GetByIdAsync(id, ct)
                              ?? throw new DomainException("Реализация не найдена.");
                    EnsureDraft(doc);
                    input = new DocumentInput
                    {
                        Number = doc.Number,
                        DocDate = doc.DocDate,
                        WarehouseId = doc.WarehouseId,
                        Comment = doc.Comment,
                        Marketplace = doc.Marketplace,
                        ExternalOrderId = doc.ExternalOrderId,
                        CommissionAmount = doc.CommissionAmount,
                        LogisticsAmount = doc.LogisticsAmount,
                        Lines = doc.Lines.OrderBy(l => l.Id).Select(l => new DocumentLineInput
                        {
                            ProductId = l.ProductId,
                            Quantity = l.Quantity,
                            Price = l.Price,
                            ConversionFactor = l.ConversionFactor,
                            LotId = l.LotId,
                            Marketplace = l.Marketplace,
                            ExternalOrderId = l.ExternalOrderId
                        }).ToList()
                    };
                    break;
                }
                case DocumentType.Issue:
                {
                    var doc = await uow.Issues.GetByIdAsync(id, ct)
                              ?? throw new DomainException("Расход не найден.");
                    EnsureDraft(doc);
                    input = new DocumentInput
                    {
                        Number = doc.Number,
                        DocDate = doc.DocDate,
                        WarehouseId = doc.WarehouseId,
                        Comment = doc.Comment,
                        Lines = doc.Lines.OrderBy(l => l.Id).Select(l => new DocumentLineInput
                        {
                            ProductId = l.ProductId,
                            Quantity = l.Quantity,
                            Price = 0m,
                            ConversionFactor = l.ConversionFactor,
                            LotId = l.LotId
                        }).ToList()
                    };
                    break;
                }
                case DocumentType.Capitalization:
                {
                    var doc = await uow.Capitalizations.GetByIdAsync(id, ct)
                              ?? throw new DomainException("Оприходывание не найдено.");
                    EnsureDraft(doc);
                    input = new DocumentInput
                    {
                        Number = doc.Number,
                        DocDate = doc.DocDate,
                        WarehouseId = doc.WarehouseId,
                        Comment = doc.Comment,
                        Lines = doc.Lines.OrderBy(l => l.Id).Select(l => new DocumentLineInput
                        {
                            ProductId = l.ProductId,
                            Quantity = l.Quantity,
                            Price = l.ReturnToOriginalLot ? 0m : l.Price,
                            ConversionFactor = l.ConversionFactor,
                            LotId = l.LotId,
                            ReturnToOriginalLot = l.ReturnToOriginalLot
                        }).ToList()
                    };
                    break;
                }
                case DocumentType.WriteOff:
                {
                    var doc = await uow.WriteOffs.GetByIdAsync(id, ct)
                              ?? throw new DomainException("Списание не найдено.");
                    EnsureDraft(doc);
                    input = new DocumentInput
                    {
                        Number = doc.Number,
                        DocDate = doc.DocDate,
                        WarehouseId = doc.WarehouseId,
                        Comment = doc.Comment,
                        WriteOffReason = doc.Reason,
                        Lines = doc.Lines.OrderBy(l => l.Id).Select(l => new DocumentLineInput
                        {
                            ProductId = l.ProductId,
                            Quantity = l.Quantity,
                            Price = 0m,
                            ConversionFactor = l.ConversionFactor,
                            LotId = l.LotId
                        }).ToList()
                    };
                    break;
                }
                case DocumentType.Transfer:
                {
                    var doc = await uow.Transfers.GetByIdAsync(id, ct)
                              ?? throw new DomainException("Перемещение не найдено.");
                    EnsureDraft(doc);
                    input = new DocumentInput
                    {
                        Number = doc.Number,
                        DocDate = doc.DocDate,
                        WarehouseId = doc.WarehouseFromId,
                        WarehouseToId = doc.WarehouseToId,
                        Comment = doc.Comment,
                        Lines = doc.Lines.OrderBy(l => l.Id).Select(l => new DocumentLineInput
                        {
                            ProductId = l.ProductId,
                            Quantity = l.Quantity,
                            Price = 0m,
                            ConversionFactor = l.ConversionFactor,
                            LotId = null
                        }).ToList()
                    };
                    break;
                }
                default:
                    throw new DomainException("Неизвестный тип документа.");
            }

            return Result<DocumentInput>.Ok(input);
        }
        catch (DomainException ex)
        {
            return Result<DocumentInput>.Fail(ex.Message);
        }
    }

    public async Task<Result> DeleteDraftAsync(
        DocumentType type, int id, CancellationToken ct = default)
    {
        try
        {
            await using var uow = _uowFactory.Create();
            await using var tx = await uow.BeginTransactionAsync(ct);

            switch (type)
            {
                case DocumentType.Receipt:
                {
                    var doc = await uow.Receipts.GetByIdAsync(id, ct) ?? throw new DomainException("Приход не найден.");
                    EnsureDraft(doc);
                    uow.Receipts.Remove(doc);
                    break;
                }
                case DocumentType.Sale:
                {
                    var doc = await uow.Sales.GetByIdAsync(id, ct) ?? throw new DomainException("Реализация не найдена.");
                    EnsureDraft(doc);
                    uow.Sales.Remove(doc);
                    break;
                }
                case DocumentType.Issue:
                {
                    var doc = await uow.Issues.GetByIdAsync(id, ct) ?? throw new DomainException("Расход не найден.");
                    EnsureDraft(doc);
                    uow.Issues.Remove(doc);
                    break;
                }
                case DocumentType.Capitalization:
                {
                    var doc = await uow.Capitalizations.GetByIdAsync(id, ct) ?? throw new DomainException("Оприходывание не найдено.");
                    EnsureDraft(doc);
                    uow.Capitalizations.Remove(doc);
                    break;
                }
                case DocumentType.WriteOff:
                {
                    var doc = await uow.WriteOffs.GetByIdAsync(id, ct) ?? throw new DomainException("Списание не найдено.");
                    EnsureDraft(doc);
                    uow.WriteOffs.Remove(doc);
                    break;
                }
                case DocumentType.Transfer:
                {
                    var doc = await uow.Transfers.GetByIdAsync(id, ct) ?? throw new DomainException("Перемещение не найдено.");
                    EnsureDraft(doc);
                    uow.Transfers.Remove(doc);
                    break;
                }
                default:
                    throw new DomainException("Неизвестный тип документа.");
            }

            await uow.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Result.Ok();
        }
        catch (DomainException ex)
        {
            return Result.Fail(ex.Message);
        }
    }

    private static List<NormalizedLine> NormalizeLines(
        DocumentType type,
        DocumentInput input,
        int warehouseId,
        IReadOnlyDictionary<int, Product> products,
        IReadOnlyDictionary<int, Unit> units,
        IReadOnlyDictionary<int, Lot> lots)
    {
        var result = new List<NormalizedLine>(input.Lines.Count);

        for (var i = 0; i < input.Lines.Count; i++)
        {
            var raw = input.Lines[i] ?? throw new DomainException($"Строка {i + 1}: отсутствуют данные строки.");
            var number = i + 1;

            if (!products.TryGetValue(raw.ProductId, out var product))
                throw new DomainException($"Строка {number}: выберите товар.");
            if (!units.TryGetValue(product.UnitId, out var unit))
                throw new DomainException($"Строка {number}: у товара «{product.Name}» не найдена единица измерения.");

            var returnToOriginalLot = type == DocumentType.Capitalization && raw.ReturnToOriginalLot;
            var priceAllowed = type is DocumentType.Receipt or DocumentType.Sale ||
                               (type == DocumentType.Capitalization && !returnToOriginalLot);
            var price = priceAllowed ? raw.Price : 0m;

            try
            {
                DocumentRules.ValidateLineValues(raw.Quantity, raw.ConversionFactor, price, unit, priceAllowed);
                _ = DocumentRules.ToStorageQuantity(raw.Quantity, raw.ConversionFactor);
            }
            catch (DomainException ex)
            {
                throw new DomainException($"Строка {number}: {ex.Message}");
            }

            int? lotId = null;
            if (type == DocumentType.Capitalization && returnToOriginalLot)
            {
                if (raw.LotId is null)
                    throw new DomainException($"Строка {number}: для возврата в исходную партию выберите партию.");
                EnsureLotMatches(raw.LotId.Value, product.Id, warehouseId, lots, number);
                lotId = raw.LotId;
            }
            else if (type is DocumentType.Sale or DocumentType.Issue or DocumentType.WriteOff)
            {
                if (raw.LotId is int selectedLotId)
                {
                    EnsureLotMatches(selectedLotId, product.Id, warehouseId, lots, number);
                    lotId = selectedLotId;
                }
            }

            Marketplace? marketplace = null;
            string? externalOrderId = null;
            if (type == DocumentType.Sale)
            {
                externalOrderId = string.IsNullOrWhiteSpace(raw.ExternalOrderId) ? null : raw.ExternalOrderId.Trim();
                marketplace = raw.Marketplace;

                if (externalOrderId is not null && marketplace is null)
                    throw new DomainException($"Строка {number}: выберите площадку для внешнего номера заказа.");
                if (externalOrderId is null && marketplace is not null)
                    throw new DomainException($"Строка {number}: укажите внешний номер заказа для выбранной площадки.");
                if (marketplace is not null && !Enum.IsDefined(typeof(Marketplace), marketplace.Value))
                    throw new DomainException($"Строка {number}: некорректная площадка.");
                if (externalOrderId is { Length: > 100 })
                    throw new DomainException($"Строка {number}: внешний номер заказа не должен превышать 100 символов.");
            }

            var amount = DocumentRules.CalculateDraftAmount(
                type, raw.Quantity, raw.ConversionFactor, price, returnToOriginalLot);

            result.Add(new NormalizedLine(
                product, unit, raw.Quantity, raw.ConversionFactor, price, amount,
                lotId, marketplace, externalOrderId, returnToOriginalLot));
        }

        return result;
    }

    private static void EnsureLotMatches(
        int lotId, int productId, int warehouseId, IReadOnlyDictionary<int, Lot> lots, int lineNumber)
    {
        if (!lots.TryGetValue(lotId, out var lot))
            throw new DomainException($"Строка {lineNumber}: партия #{lotId} не найдена.");
        if (lot.ProductId != productId)
            throw new DomainException($"Строка {lineNumber}: партия #{lotId} относится к другому товару.");
        if (lot.WarehouseId != warehouseId)
            throw new DomainException($"Строка {lineNumber}: партия #{lotId} находится на другом складе.");
    }

    private static void ApplyHeader(IDocument doc, DocumentInput input, string? comment)
    {
        doc.DocDate = input.DocDate;
        doc.WarehouseId = input.WarehouseId;
        doc.Comment = comment;
    }

    private static void ApplySaleFields(Sale doc, DocumentInput input)
    {
        doc.Marketplace = input.Marketplace;
        doc.ExternalOrderId = string.IsNullOrWhiteSpace(input.ExternalOrderId)
            ? null
            : input.ExternalOrderId.Trim();
        doc.CommissionAmount = input.CommissionAmount;
        doc.LogisticsAmount = input.LogisticsAmount;
    }

    private static void ApplyReceiptFields(Receipt doc, DocumentInput input)
    {
        doc.Kind = input.Kind;
        doc.ExpectedDeliveryDate = input.Kind == ReceiptKind.InTransit
            ? input.ExpectedDeliveryDate
            : null;
    }

    private static void EnsureDraft(IDocument doc)
    {
        if (doc.Status != DocumentStatus.Draft)
            throw new DomainException("Редактировать и удалять можно только черновик документа.");
        if (doc.ReversedAt is not null)
            throw new DomainException("Документ сторнирован и недоступен для изменения.");
    }

    private static async Task ClearLinesAsync<TLine>(
        IWmsUnitOfWork uow, List<TLine> lines, CancellationToken ct)
    {
        if (lines.Count == 0)
            return;

        // Сначала фиксируем удаление старых строк, чтобы не конфликтовать с уникальными индексами
        // (например, (Marketplace, ExternalOrderId)) при вставке новых строк в той же транзакции.
        lines.Clear();
        await uow.SaveChangesAsync(ct);
    }

    private static string ResolveNumber(
        IEnumerable<string> existingNumbers,
        bool requestedNumberTaken,
        string? requestedNumber,
        DocumentType type)
    {
        var requested = requestedNumber?.Trim();
        if (!string.IsNullOrEmpty(requested))
        {
            if (requested.Length > 32)
                throw new DomainException("Номер документа не должен превышать 32 символа.");
            if (requestedNumberTaken)
                throw new DomainException($"Документ с номером «{requested}» уже существует.");
            return requested;
        }

        return DocumentNumberPolicy.Next(type, existingNumbers);
    }
}
