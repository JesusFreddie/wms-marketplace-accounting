# Архитектура WMS

Прототип построен как монолитное Blazor Web App (Interactive Server) с классическим разделением на слои и функциональным ядром проведения документов. Внешних сервисов и брокеров нет: всё работает с локальной SQLite-базой.

## Слои и зависимости

```mermaid
flowchart TB
    subgraph Web["src/Wms.Web — Blazor Server"]
        Pages["Razor-страницы и компоненты"]
        Picker["ProductPicker + ProductPickerService"]
        Drawer["Drawer + drawer.js"]
        DIWeb["WebEntry: DI, миграции, сидирование"]
    end

    subgraph App["src/Wms.Application — прикладной слой"]
        DocSvc["DocumentService / DocumentQueryService"]
        PostSvc["DocumentPostingService"]
        CatalogSvc["CatalogService / ProductSearchService"]
        ReportSvc["ReportService"]
        ExpenseSvc["ExpenseService"]
        TransitSvc["TransitService"]
        Uow["IWmsUnitOfWork / репозитории"]
    end

    subgraph Domain["src/Wms.Domain — модель и чистые правила"]
        Entities["Сущности: документы, Lot, StockMovement, TransitItem, ExpenseEntry"]
        Rules["DocumentRules, PostingPlanner, ReversalPlanner, FifoAllocator"]
        Enums["Перечисления и подписи"]
    end

    subgraph Infra["src/Wms.Infrastructure"]
        DbContext["WmsDbContext + миграции"]
        Repos["Реализации репозиториев EF Core"]
        Seeder["DemoDataSeeder"]
    end

    Sqlite[("wms.db — SQLite")]

    Pages --> DocSvc
    Pages --> CatalogSvc
    Pages --> ReportSvc
    Pages --> ExpenseSvc
    Pages --> TransitSvc
    Pages --> Picker
    Pages --> Drawer
    Picker --> CatalogSvc
    DIWeb --> Seeder
    DocSvc --> Uow
    PostSvc --> Uow
    CatalogSvc --> Uow
    ReportSvc --> Uow
    ExpenseSvc --> Uow
    TransitSvc --> Uow
    Uow --> Repos
    Repos --> DbContext
    DbContext --> Sqlite
    Uow --> Entities
    Uow --> Rules
    Entities --> Enums
```

Правила ссылок: `Domain` не зависит ни от чего, `Application` зависит только от `Domain`, `Infrastructure` — от `Application` и `Domain`, `Web` связывает `Application`/`Domain` и `Infrastructure` как композиционный корень.

## Документы и проведение

Шесть типов документов (`Receipt`, `Sale`, `Issue`, `Capitalization`, `WriteOff`, `Transfer`) имеют отдельные таблицы шапок и строк. Жизненный цикл:

```mermaid
sequenceDiagram
    participant UI as Форма / Drawer
    participant DS as DocumentService
    participant PS as DocumentPostingService
    participant PP as PostingPlanner (pure)
    participant RP as ReversalPlanner (pure)
    participant DB as IWmsUnitOfWork / SQLite

    UI->>DS: SaveDraftAsync(type, input)
    DS->>DB: проверка справочников, строк и идемпотентности
    DS->>DB: сохранить Draft (без движений)
    UI->>PS: PostAsync(type, id)
    PS->>DB: загрузить документ и остатки партий склада
    PS->>PP: Calculate(snapshot, products, units, lots, now)
    PP-->>PS: PostingPlan (партии, движения, транзит)
    PS->>DB: применить движения StockMovement и LotConsumption
    PS->>DB: MarkPosted + синхронизировать удержания реализации
    UI->>PS: ReverseAsync(type, id)
    PS->>DB: загрузить исходные движения
    PS->>RP: Calculate(movements, доступные остатки партий)
    RP-->>PS: обратные движения со ссылкой ReversalOfMovementId
    PS->>DB: сохранить сторно, выставить ReversedAt
    PS->>DB: для Sale — сторно связанных ExpenseEntry
```

Чистые планировщики не знают о EF Core; `DocumentPostingService` — imperative shell, который читает состояние, вызывает ядро и применяет план к сущностям в одной транзакции.

## Складской контур: StockMovement и партии

`StockMovement` — единственный источник истины по остаткам и себестоимости. Каждая строка документа превращается в движения:

- приход и оприходование — положительное количество и сумма; новая партия получает `LotId`;
- расход, списание, перемещение, реализация — отрицательное количество и сумма; расходные движения получают разбивку `LotConsumption` по списанным партиям;
- сторно — обратные движения с `ReversalOfMovementId`; исходные не изменяются.

Остаток партии выводится из движений с прямым `LotId` минус нетто списания из `LotConsumption`. FIFO-распределение выполняет `FifoAllocator` по порядку `DocDate`, затем `Id`. Перемещение создаёт расход на складе-источнике и приход на складе-получателе с той же себестоимостью.

## Товары в пути

`TransitItem` — отдельный регистр, не входящий в `StockMovement` и не влияющий на остатки/себестоимость. Проведение прихода с типом `InTransit` создаёт строки регистра и не создаёт партии/движения. Оприходование (`ArriveReceiptAsync` / `ArriveTransitItemAsync`) создаёт `Lot` и приходные `StockMovement` датой фактического поступления; строка переводится в `Arrived`. Сторно прихода «в пути» переводит строки в `Cancelled` (если часть уже оприходована — сначала сторнирует соответствующие движения). Страница `/transit` агрегирует регистр по товару и складу назначения, количества группируются по ОКЕИ.

## Затраты и финансовая аналитика

`ExpenseEntry` — отдельный регистр денежных затрат, не связанный с документом «Расход товара». Запись содержит вид (`ExpenseKind`), дату, сумму, НДС, валюту, площадку, необязательные привязки к продаже/строке/товару/складу, денормализованный месяц `Period`, источник, `ExternalKey`, статус и `ReversalOfEntryId`.

- Черновик не попадает в отчёты.
- Проведённая запись не редактируется; исправление — сторно с отрицательной суммой и ссылкой на исходную. Пара «запись + сторно» даёт ноль.
- Удержания площадки из формы реализации создают `ExpenseEntry` с `Source = SaleForm`, `SaleId`, ключами `sale:{SaleId}:commission` и `sale:{SaleId}:logistics`. Повторное сохранение тех же сумм идемпотентно, изменение суммы — сторно + новая запись. Сторно реализации автоматически сторнирует связанные затраты.
- `ReportService` строит ступени прибыли: выручка → валовая прибыль (выручка − FIFO-себестоимость) → маржинальная прибыль (− переменные затраты) → чистая прибыль (− косвенные затраты). Фильтр по площадкам применяется ко всем ступеням.
- Разрез по маркетплейсам считает те же ступени по площадкам; затраты без площадки показываются отдельной строкой «Вне площадок» и не выглядят убыточной площадкой.
- `GetProductProfitabilityAsync` распределяет косвенные затраты по выручке пропорционально, не перераспределяя прямые затраты; остаток округления относится на товар с наибольшей выручкой. Переменные затраты без привязки выводятся отдельной строкой «Нераспределённые переменные затраты», чтобы итоги страницы сходились с дашбордом.

```mermaid
flowchart LR
    Sale["Sale + удержания"] -->|SyncSaleExpenses| Expense["ExpenseEntry (Posted)"]
    Manual["Форма «Затраты»"] --> Expense
    Expense -->|фильтр Status=Posted| Report["ReportService"]
    Stock["StockMovement"] -->|FIFO-себестоимость| Report
    Sale -->|выручка| Report
    Report --> Dash["Дашборд и детализации"]
    Report --> Mps["Разрез по площадкам"]
    Report --> Prod["Прибыльность по товарам"]
```

## Поиск товаров

`IProductSearchService` / `ProductSearchService` выполняет серверный поиск через `IProductSearchRepository`: фильтры по тексту, складу, наличию, архивности, единице и площадке, сортировку и пагинацию (по умолчанию 50, максимум 200). Поиск идёт по денормализованному `Product.SearchText` (SKU, наименование, штрихкод, внешние SKU площадок в нижнем регистре), запрос нормализуется и разбивается на слова с логикой И; числовой запрос ищет по SKU/штрихкоду. Используется в `ProductPicker` (все шесть документов и форма затраты) и в каталоге «Товары».

## Как подключить новый модуль

1. Добавить доменные сущности/перечисления в `Wms.Domain` и правила, не зависящие от EF Core.
2. Описать контракты репозиториев и DTO в `Wms.Application`, добавить их в `IWmsUnitOfWork`.
3. Реализовать репозитории в `Wms.Infrastructure`, настроить `WmsDbContext` и создать миграцию (`make migrate MIGRATION=...`).
4. Если модуль участвует в проведении документов — расширить чистые планировщики `PostingPlanner`/`ReversalPlanner` и применить план в `DocumentPostingService` в той же транзакции.
5. Добавить сервис прикладного слоя и зарегистрировать его в `DependencyInjection`.
6. Добавить страницы/компоненты в `Wms.Web`, при необходимости расширить Drawer/ProductPicker; обновить навигацию.
7. Покрыть правила xUnit-тестами на `WmsTestHost` (SQLite in-memory, реальные сервисы), обновить сид и документацию.
