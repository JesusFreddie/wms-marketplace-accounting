using Wms.Domain.Enums;

namespace Wms.Domain.Entities;

/// <summary>Партия товара на складе.</summary>
public class Lot
{
    public int Id { get; set; }
    public int ProductId { get; set; }
    public int WarehouseId { get; set; }
    public int? ReceiptLineId { get; set; }
    public int? CapitalizationLineId { get; set; }
    public int? TransferLineId { get; set; }

    /// <summary>Цена за единицу хранения.</summary>
    public decimal UnitCost { get; set; }
    public decimal InitialQuantity { get; set; }
    public DateOnly DocDate { get; set; }
}

/// <summary>
/// Регистр движений — единственный источник истины по остаткам и себестоимости.
/// Quantity и Amount со знаком: приход «+», расход «−».
/// </summary>
public class StockMovement
{
    public int Id { get; set; }
    public DocumentType DocType { get; set; }
    public int DocumentId { get; set; }
    public int DocLineId { get; set; }
    public DateOnly DocDate { get; set; }
    public int WarehouseId { get; set; }
    public int ProductId { get; set; }

    /// <summary>Заполняется для движений, относящихся к одной партии (приход, возврат в партию, сторно прихода).</summary>
    public int? LotId { get; set; }

    public decimal Quantity { get; set; }
    public decimal Amount { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Ссылка на сторнируемое движение. Заполнено только у обратных движений.</summary>
    public int? ReversalOfMovementId { get; set; }

    public List<LotConsumption> Consumptions { get; set; } = new();

    public bool IsReversal => ReversalOfMovementId.HasValue;
}

/// <summary>
/// Разбивка расходного движения по партиям. Величины хранятся положительными:
/// для исходного расходного движения это списанное количество/стоимость,
/// для сторнирующего движения — восстановленное количество/стоимость.
/// </summary>
public class LotConsumption
{
    public int Id { get; set; }
    public int MovementId { get; set; }
    public int LotId { get; set; }
    public decimal Quantity { get; set; }
    public decimal UnitCost { get; set; }
    public decimal Amount { get; set; }
}
