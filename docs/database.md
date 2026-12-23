# Структура базы данных

База — SQLite-файл `src/Wms.Web/wms.db`, создаётся и обновляется миграциями EF Core (`src/Wms.Infrastructure/Migrations`). Денежные и количественные величины хранятся как `decimal` (в SQLite EF Core маппит их в `TEXT` с фиксированной точностью), даты документа — `DateOnly`, моменты — `DateTimeOffset`.

## ER-диаграмма

```mermaid
erDiagram
    Units ||--o{ Products : "измеряет"
    Products ||--o{ MarketplaceSkus : "имеет"
    Products ||--o{ ReceiptLines : ""
    Products ||--o{ SaleLines : ""
    Products ||--o{ IssueLines : ""
    Products ||--o{ CapitalizationLines : ""
    Products ||--o{ WriteOffLines : ""
    Products ||--o{ TransferLines : ""
    Products ||--o{ Lots : ""
    Products ||--o{ StockMovements : ""
    Products ||--o{ TransitItems : ""
    Products ||--o{ ExpenseEntries : "опционально"

    Warehouses ||--o{ Receipts : ""
    Warehouses ||--o{ Sales : ""
    Warehouses ||--o{ Issues : ""
    Warehouses ||--o{ Capitalizations : ""
    Warehouses ||--o{ WriteOffs : ""
    Warehouses ||--o{ Transfers : "from/to"
    Warehouses ||--o{ Lots : ""
    Warehouses ||--o{ StockMovements : ""
    Warehouses ||--o{ TransitItems : "назначение"
    Warehouses ||--o{ ExpenseEntries : "опционально"

    Receipts ||--o{ ReceiptLines : ""
    Receipts ||--o{ TransitItems : ""
    ReceiptLines ||--o| TransitItems : "строка в пути"
    Sales ||--o{ SaleLines : ""
    Issues ||--o{ IssueLines : ""
    Capitalizations ||--o{ CapitalizationLines : ""
    WriteOffs ||--o{ WriteOffLines : ""
    Transfers ||--o{ TransferLines : ""

    Lots ||--o{ StockMovements : "прямой LotId"
    Lots ||--o{ LotConsumptions : ""
    StockMovements ||--o{ LotConsumptions : "разбивка"
    StockMovements ||--o| StockMovements : "ReversalOfMovementId"

    ExpenseKinds ||--o{ ExpenseEntries : ""
    ExpenseEntries ||--o| ExpenseEntries : "ReversalOfEntryId"
    Sales ||--o{ ExpenseEntries : "удержания"
    SaleLines ||--o{ ExpenseEntries : "привязка"
```

## Ключевые таблицы

| Таблица | Назначение | Ключевые поля и ограничения |
|---|---|---|
| `Units` | Единицы измерения по ОКЕИ | `OkeiCode` уникален; `AllowsFractional` |
| `Warehouses` | Склады | `Code` уникален; `Kind` (`Own`/`Fbo`/`Transit`) |
| `Products` | Номенклатура | `Sku` уникален; `Barcode` уникален среди непустых (фильтрованный индекс `Barcode IS NOT NULL`); `SearchText` — денормализованный индекс поиска; индексы `Name`, `Barcode`, `SearchText` |
| `MarketplaceSkus` | Внешние артикулы площадок | уникальный `(Marketplace, ExternalSku)`; индекс `ExternalSku` |
| `Receipts` / `ReceiptLines` | Приход (обычный и «в пути») | `Number` уникален; `Kind`; `ExpectedDeliveryDate`, `ArrivedAt`; `ReceiptLineId` в `TransitItems` уникален |
| `Sales` / `SaleLines` | Реализация | `Number` уникален; шапка: `Marketplace?`, `ExternalOrderId?`, `CommissionAmount?`, `LogisticsAmount?`; строка: `Marketplace?`, `ExternalOrderId?`, уникальный `(Marketplace, ExternalOrderId)` |
| `Issues`, `Capitalizations`, `WriteOffs`, `Transfers` (+ строки) | Расход без выручки, оприходование, списание, перемещение | `Number` уникален в таблице; у `WriteOff` — `Reason`; у `Transfer` — `WarehouseFromId`/`WarehouseToId`; у `CapitalizationLine` — `ReturnToOriginalLot` |
| `Lots` | Партии | `UnitCost` (18,4), `InitialQuantity` (18,3), `DocDate`; ссылки на строку-источник (`ReceiptLineId`/`CapitalizationLineId`/`TransferLineId`); индекс `(WarehouseId, ProductId, DocDate)` |
| `StockMovements` | Регистр движений — источник истины по остаткам и себестоимости | `Quantity` и `Amount` со знаком; `DocType`, `DocumentId`, `DocLineId`, `DocDate`, `WarehouseId`, `ProductId`, `LotId?`, `ReversalOfMovementId?`; индексы по документу, складу/товару/дате, `DocDate`, `LotId`, `ReversalOfMovementId` |
| `LotConsumptions` | Разбивка расходного/сторнирующего движения по партиям | `MovementId`, `LotId`, положительные `Quantity`/`UnitCost`/`Amount`; индексы `LotId`, `MovementId` |
| `TransitItems` | Регистр товаров в пути | `ReceiptId`, `ReceiptLineId` (уникален), `ProductId`, `WarehouseId`, `DocDate`, `ExpectedDeliveryDate`, `Quantity`, `UnitId`, `Price`, `Amount`, `Status`, `CreatedAt`, `ArrivedAt` |
| `ExpenseKinds` | Справочник видов затрат | `Code` уникален; `IsVariable`; `SortOrder`; предустановленные 8 видов в миграции |
| `ExpenseEntries` | Регистр денежных затрат | `ExpenseKindId`, `ExpenseDate`, `Amount`, `VatAmount?`, `Currency`, `Marketplace?`, `SaleId?`, `SaleLineId?`, `ProductId?`, `WarehouseId?`, `Period` (`YYYY-MM`), `Source`, `ExternalKey?`, `Comment?`, `DocumentNumber?`, `Status`, `PostedAt?`, `CreatedAt`, `ReversalOfEntryId?`; уникальный индекс `(ExternalKey, Marketplace)` с фильтром `ExternalKey IS NOT NULL` |

## Правила неизменяемости и учёта

- **Проведённый документ не редактируется и не удаляется.** Редактирование/удаление доступно только для `Status = Draft`; для проведённого документа выставляется `ReversedAt` и создаются обратные движения (`ReversalOfMovementId`) в той же транзакции.
- **Партии и остатки не хранятся как изменяемые счётчики**: `LotBalance` вычисляется из `StockMovements` и `LotConsumptions`. Поэтому любая корректировка остатка — это новая запись регистра или сторно-пара.
- **Сторно-пары** дают ноль в периоде: сторно-движения сохраняют дату исходного документа; сторно-затраты копируют дату и период исходной записи. Исходные записи не изменяются.
- **Затраты** после проведения (`ExpenseStatus.Posted`) не редактируются; исправление — новая запись с отрицательной `Amount` и `ReversalOfEntryId = original.Id`. Черновик (`Draft`) не участвует в отчётах.
- **Идемпотентность**: проданные заказы ограничены парой `(Marketplace, ExternalOrderId)` на строке и на шапке реализации; удержания и импортные затраты — ключом `ExternalKey`; повторная запись не создаёт дубль.
- **Товары в пути** не создают `StockMovement` и `Lot` до оприходования. Повторное оприходование строки запрещено; отмена переводит строки в `Cancelled` без удаления истории.

## DDL и миграции

Полный DDL находится в миграциях:

- `src/Wms.Infrastructure/Migrations/20261222194432_InitialCreate.cs` — базовые справочники, документы, партии, регистр;
- `20261223161238_AddTransfer.cs` — перемещения;
- `20261223162450_AddTransit.cs` — регистр товаров в пути;
- `20261223170552_AddProductSearch.cs` — штрихкод, поисковое поле и индексы;
- `20261223172842_AddExpensesAndBarcodeUnique.cs` — таблицы затрат, поля удержаний в реализации, предустановленные виды затрат, уникальный фильтрованный индекс по `Products.Barcode`, разведение старых дублей штрихкодов.

Пример фрагмента DDL таблицы затрат:

```sql
CREATE TABLE "ExpenseEntries" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_ExpenseEntries" PRIMARY KEY AUTOINCREMENT,
    "ExpenseKindId" INTEGER NOT NULL,
    "ExpenseDate" TEXT NOT NULL,
    "Amount" TEXT NOT NULL,
    "VatAmount" TEXT NULL,
    "Currency" TEXT NOT NULL,
    "Marketplace" TEXT NULL,
    "SaleId" INTEGER NULL,
    "SaleLineId" INTEGER NULL,
    "ProductId" INTEGER NULL,
    "WarehouseId" INTEGER NULL,
    "Period" TEXT NOT NULL,
    "Source" TEXT NOT NULL,
    "ExternalKey" TEXT NULL,
    "Comment" TEXT NULL,
    "DocumentNumber" TEXT NULL,
    "Status" TEXT NOT NULL,
    "PostedAt" TEXT NULL,
    "CreatedAt" TEXT NOT NULL,
    "ReversalOfEntryId" INTEGER NULL,
    CONSTRAINT "FK_ExpenseEntries_ExpenseKinds_ExpenseKindId" FOREIGN KEY ("ExpenseKindId") REFERENCES "ExpenseKinds" ("Id"),
    CONSTRAINT "FK_ExpenseEntries_Sales_SaleId" FOREIGN KEY ("SaleId") REFERENCES "Sales" ("Id")
);
CREATE UNIQUE INDEX "IX_ExpenseEntries_ExternalKey_Marketplace"
    ON "ExpenseEntries" ("ExternalKey", "Marketplace")
    WHERE "ExternalKey" IS NOT NULL;
```
