-- Отчёт: ключевые показатели по товарам (выручка, себестоимость, валовая прибыль, маржа).
-- Согласован с ReportService: учитываются проведённые и не сторнированные реализации;
-- себестоимость берётся из StockMovement по FIFO-списаниям (DocType = 'Sale', исходные движения).
-- Для фильтра по периоду добавьте в оба CTE условие:
--   AND s.DocDate BETWEEN :from AND :to
-- (формат дат в SQLite — 'YYYY-MM-DD').

WITH revenue AS (
    SELECT
        sl.ProductId,
        SUM(sl.Quantity) AS QuantitySold,
        SUM(sl.Amount)   AS Revenue
    FROM SaleLines sl
    JOIN Sales s ON s.Id = sl.SaleId
    WHERE s.Status = 'Posted'
      AND s.ReversedAt IS NULL
    GROUP BY sl.ProductId
),
cogs AS (
    SELECT
        m.ProductId,
        SUM(-m.Amount) AS CostOfGoods
    FROM StockMovements m
    JOIN Sales s ON s.Id = m.DocumentId
    WHERE m.DocType = 'Sale'
      AND m.ReversalOfMovementId IS NULL
      AND s.Status = 'Posted'
      AND s.ReversedAt IS NULL
    GROUP BY m.ProductId
)
SELECT
    p.Sku,
    p.Name                                   AS ProductName,
    u.ShortName                              AS Unit,
    COALESCE(r.QuantitySold, 0)              AS QuantitySold,
    ROUND(COALESCE(r.Revenue, 0), 2)         AS Revenue,
    ROUND(COALESCE(c.CostOfGoods, 0), 2)     AS CostOfGoods,
    ROUND(COALESCE(r.Revenue, 0) - COALESCE(c.CostOfGoods, 0), 2) AS GrossProfit,
    CASE
        WHEN COALESCE(r.Revenue, 0) = 0 THEN NULL
        ELSE ROUND((COALESCE(r.Revenue, 0) - COALESCE(c.CostOfGoods, 0)) * 100.0
                   / COALESCE(r.Revenue, 0), 2)
    END                                      AS GrossMarginPercent
FROM Products p
JOIN Units u ON u.Id = p.UnitId
LEFT JOIN revenue r ON r.ProductId = p.Id
LEFT JOIN cogs c ON c.ProductId = p.Id
WHERE COALESCE(r.Revenue, 0) <> 0
   OR COALESCE(c.CostOfGoods, 0) <> 0
ORDER BY GrossProfit DESC, p.Sku;
