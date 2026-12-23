using System.Globalization;
using Wms.Application.Abstractions;
using Wms.Application.Common;
using Wms.Application.Models;
using Wms.Application.Services;
using Wms.Domain.Entities;
using Wms.Domain.Enums;

namespace Wms.Infrastructure.Persistence;

/// <summary>
/// Наполняет пустую базу демонстрационными данными через прикладные сервисы,
/// чтобы все документы прошли реальное проведение, FIFO и сторнирование.
/// </summary>
public sealed class DemoDataSeeder
{
    private readonly CatalogService _catalog;
    private readonly DocumentService _documents;
    private readonly DocumentPostingService _posting;
    private readonly ExpenseService _expenses;
    private readonly IWmsUnitOfWorkFactory _uowFactory;
    private readonly IClock _clock;

    public DemoDataSeeder(
        CatalogService catalog,
        DocumentService documents,
        DocumentPostingService posting,
        IWmsUnitOfWorkFactory uowFactory,
        IClock clock,
        ExpenseService? expenses = null)
    {
        _catalog = catalog;
        _documents = documents;
        _posting = posting;
        _expenses = expenses ?? new ExpenseService(uowFactory, clock);
        _uowFactory = uowFactory;
        _clock = clock;
    }

    public async Task SeedAsync(CancellationToken ct = default)
    {
        await using (var uow = _uowFactory.Create())
        {
            if ((await uow.Warehouses.GetAllAsync(ct)).Count > 0 ||
                (await uow.Products.GetAllAsync(ct)).Count > 0)
            {
                return;
            }
        }

        // ---- Единицы
        var unitSh = await MustAsync(_catalog.SaveUnitAsync(
            new UnitInput { OkeiCode = "796", Name = "Штука", ShortName = "шт", AllowsFractional = false }, ct));
        var unitKg = await MustAsync(_catalog.SaveUnitAsync(
            new UnitInput { OkeiCode = "166", Name = "Килограмм", ShortName = "кг", AllowsFractional = true }, ct));
        var unitL = await MustAsync(_catalog.SaveUnitAsync(
            new UnitInput { OkeiCode = "112", Name = "Литр", ShortName = "л", AllowsFractional = true }, ct));
        var unitPack = await MustAsync(_catalog.SaveUnitAsync(
            new UnitInput { OkeiCode = "778", Name = "Упаковка", ShortName = "упак", AllowsFractional = false }, ct));

        // ---- Склады
        var mainId = await MustAsync(_catalog.SaveWarehouseAsync(
            new WarehouseInput { Code = "MAIN", Name = "Основной склад", Kind = WarehouseKind.Own }, ct));
        var ozonFboId = await MustAsync(_catalog.SaveWarehouseAsync(
            new WarehouseInput { Code = "OZON_FBO", Name = "Ozon FBO (Подольск)", Kind = WarehouseKind.Fbo }, ct));
        _ = await MustAsync(_catalog.SaveWarehouseAsync(
            new WarehouseInput { Code = "WB_FBO", Name = "Wildberries FBO (Коледино)", Kind = WarehouseKind.Fbo }, ct));
        _ = await MustAsync(_catalog.SaveWarehouseAsync(
            new WarehouseInput { Code = "TRANSIT", Name = "Транзитный склад", Kind = WarehouseKind.Transit }, ct));

        // ---- Товары
        var jacket = await MustAsync(_catalog.SaveProductAsync(
            new ProductInput { Sku = "SKU-001", Name = "Куртка зимняя «Арктика»", UnitId = unitSh, VatRate = 20, Barcode = "4600000000011" }, ct));
        var mug = await MustAsync(_catalog.SaveProductAsync(
            new ProductInput { Sku = "SKU-002", Name = "Термокружка 500 мл", UnitId = unitSh, VatRate = 20, Barcode = "4600000000028" }, ct));
        var coffee = await MustAsync(_catalog.SaveProductAsync(
            new ProductInput { Sku = "SKU-003", Name = "Кофе в зёрнах Arabica", UnitId = unitKg, VatRate = 10, Barcode = "4600000000035" }, ct));
        var tea = await MustAsync(_catalog.SaveProductAsync(
            new ProductInput { Sku = "SKU-004", Name = "Чай зелёный листовой", UnitId = unitKg, VatRate = 10, Barcode = "4600000000042" }, ct));
        var organizer = await MustAsync(_catalog.SaveProductAsync(
            new ProductInput { Sku = "SKU-005", Name = "Органайзер для белья", UnitId = unitSh, VatRate = 20, Barcode = "4600000000059" }, ct));
        var candle = await MustAsync(_catalog.SaveProductAsync(
            new ProductInput { Sku = "SKU-006", Name = "Свеча ароматическая «Хвоя»", UnitId = unitSh, VatRate = 20, Barcode = "4600000000066" }, ct));

        // ---- Внешние SKU маркетплейсов
        await MustAsync(_catalog.SaveMarketplaceSkuAsync(new MarketplaceSkuInput { ProductId = jacket, Marketplace = Marketplace.Ozon, ExternalSku = "OZ-1001" }, ct));
        await MustAsync(_catalog.SaveMarketplaceSkuAsync(new MarketplaceSkuInput { ProductId = jacket, Marketplace = Marketplace.Wildberries, ExternalSku = "WB-2001" }, ct));
        await MustAsync(_catalog.SaveMarketplaceSkuAsync(new MarketplaceSkuInput { ProductId = mug, Marketplace = Marketplace.Ozon, ExternalSku = "OZ-1002" }, ct));
        await MustAsync(_catalog.SaveMarketplaceSkuAsync(new MarketplaceSkuInput { ProductId = mug, Marketplace = Marketplace.Wildberries, ExternalSku = "WB-2002" }, ct));
        await MustAsync(_catalog.SaveMarketplaceSkuAsync(new MarketplaceSkuInput { ProductId = coffee, Marketplace = Marketplace.Ozon, ExternalSku = "OZ-1003" }, ct));
        await MustAsync(_catalog.SaveMarketplaceSkuAsync(new MarketplaceSkuInput { ProductId = organizer, Marketplace = Marketplace.Wildberries, ExternalSku = "WB-2005" }, ct));
        await MustAsync(_catalog.SaveMarketplaceSkuAsync(new MarketplaceSkuInput { ProductId = candle, Marketplace = Marketplace.Ozon, ExternalSku = "OZ-1006" }, ct));

        // ---- Расширенный каталог: несколько сотен товаров для проверки поиска, фильтров и страниц.
        var collections = new[]
        {
            "Classic", "Ocean", "Forest", "Sand", "Berry", "Nord", "Urban", "Soft",
            "Active", "Home", "Travel", "Winter", "Spring", "Cloud", "Stone", "Sun"
        };
        var shSpecs = new[] { "Mini", "Standard", "Plus", "XL", "Compact", "Large", "Classic", "Light" };
        var kgSpecs = new[] { "250 г", "500 г", "1 кг", "2 кг", "Mini", "Standard" };
        var lSpecs = new[] { "250 мл", "500 мл", "1 л", "2 л", "3 л", "5 л" };
        var packSpecs = new[] { "10 шт", "20 шт", "50 шт", "100 шт", "2 шт", "5 шт" };
        var shFamilies = new[]
        {
            "Термокружка", "Кружка керамическая", "Бутылка спортивная", "Рюкзак городской",
            "Сумка-шоппер", "Органайзер настольный", "Плед флисовый", "Подушка декоративная",
            "Свеча ароматическая", "Лампа настольная", "Кабель USB-C", "Чехол для телефона",
            "Наушники беспроводные", "Колонка портативная", "Носки хлопковые", "Футболка базовая",
            "Худи оверсайз", "Перчатки зимние"
        };
        var kgFamilies = new[]
        {
            "Кофе в зёрнах", "Чай листовой", "Мёд цветочный", "Специи для гриля",
            "Орехи миндаль", "Крупа гречневая", "Смесь для выпечки", "Сушёные ягоды",
            "Какао-порошок", "Семечки тыквенные"
        };
        var lFamilies = new[]
        {
            "Масло оливковое", "Средство для мытья посуды", "Гель для стирки", "Шампунь",
            "Напиток кокосовый", "Уксус яблочный", "Кондиционер для белья", "Сироп ванильный",
            "Средство для стёкол", "Молоко растительное"
        };
        var packFamilies = new[]
        {
            "Салфетки влажные", "Пакеты для мусора", "Губки для посуды", "Полотенца бумажные",
            "Пакеты с зип-застёжкой", "Ватные диски", "Салфетки для уборки", "Плёнка пищевая",
            "Перчатки хозяйственные", "Фильтры для кофеварки"
        };

        var generated = new List<(int ProductId, bool IsActive, decimal Price, decimal Quantity, bool HasStock)>();
        var nextSku = 7;
        var generatedIndex = 0;

        async Task GenerateGroupAsync(string[] families, string[] groupSpecs, int unitId, bool fractional, decimal basePrice, int count)
        {
            for (var i = 0; i < count; i++)
            {
                var familyIndex = i % families.Length;
                var family = families[familyIndex];
                var collection = collections[(i / families.Length) % collections.Length];
                var specIndex = (i + familyIndex) % groupSpecs.Length;
                if (string.Equals(groupSpecs[specIndex], collection, StringComparison.OrdinalIgnoreCase))
                    specIndex = (specIndex + 1) % groupSpecs.Length;
                var spec = groupSpecs[specIndex];
                var name = $"{family} «{collection}» {spec}";
                var skuNumber = nextSku++;
                var sku = $"SKU-{skuNumber:000}";
                var isActive = i % 19 != 0;
                var barcode = generatedIndex % 2 == 0
                    ? BuildEan13("4600002" + skuNumber.ToString("00000", CultureInfo.InvariantCulture))
                    : null;

                var id = await MustAsync(_catalog.SaveProductAsync(new ProductInput
                {
                    Sku = sku,
                    Name = name,
                    UnitId = unitId,
                    VatRate = unitId == unitKg ? 10m : 20m,
                    IsActive = isActive,
                    Barcode = barcode
                }, ct));

                var price = basePrice + (generatedIndex * 37 % 900);
                var quantity = fractional ? 5m + (generatedIndex % 15) + 0.5m : 5m + generatedIndex % 25;
                var hasStock = (isActive && generatedIndex % 4 != 0) || (!isActive && generatedIndex % 2 == 0);
                generated.Add((id, isActive, price, quantity, hasStock));
                generatedIndex++;
            }
        }

        await GenerateGroupAsync(shFamilies, shSpecs, unitSh, fractional: false, basePrice: 180m, count: 75);
        await GenerateGroupAsync(kgFamilies, kgSpecs, unitKg, fractional: true, basePrice: 320m, count: 75);
        await GenerateGroupAsync(lFamilies, lSpecs, unitL, fractional: true, basePrice: 210m, count: 75);
        await GenerateGroupAsync(packFamilies, packSpecs, unitPack, fractional: false, basePrice: 90m, count: 75);

        for (var i = 0; i < generated.Count; i++)
        {
            var productId = generated[i].ProductId;
            if (i % 3 != 0)
            {
                await MustAsync(_catalog.SaveMarketplaceSkuAsync(new MarketplaceSkuInput
                {
                    ProductId = productId, Marketplace = Marketplace.Ozon, ExternalSku = $"OZ-{20000 + i}"
                }, ct));
            }

            if (i % 5 != 0)
            {
                await MustAsync(_catalog.SaveMarketplaceSkuAsync(new MarketplaceSkuInput
                {
                    ProductId = productId, Marketplace = Marketplace.Wildberries, ExternalSku = $"WB-{30000 + i}"
                }, ct));
            }

            if (i % 11 == 0)
            {
                await MustAsync(_catalog.SaveMarketplaceSkuAsync(new MarketplaceSkuInput
                {
                    ProductId = productId, Marketplace = Marketplace.Other, ExternalSku = $"OT-{40000 + i}"
                }, ct));
            }
        }

        var today = DateOnly.FromDateTime(_clock.UtcNow.UtcDateTime);
        DateOnly D(int offsetDays) => today.AddDays(offsetDays);

        // ---- Расширенный каталог: остатки по двум партиям, часть товаров без остатка и архивные.
        var stocked = generated.Where(g => g.HasStock).ToList();
        if (stocked.Count > 0)
        {
            await PostAsync(DocumentType.Receipt, new DocumentInput
            {
                DocDate = D(-55),
                WarehouseId = mainId,
                Comment = "Расширенный ассортимент: первичная поставка",
                Lines = stocked
                    .Select(g => Line(g.ProductId, g.Quantity, g.Price))
                    .ToList()
            }, ct);

            await PostAsync(DocumentType.Receipt, new DocumentInput
            {
                DocDate = D(-46),
                WarehouseId = mainId,
                Comment = "Расширенный ассортимент: допоставка",
                Lines = stocked
                    .Where((_, index) => index % 3 == 0)
                    .Select(g => Line(g.ProductId, 1m, Math.Round(g.Price * 1.15m, 2)))
                    .ToList()
            }, ct);
        }

        // ---- Приходы
        await PostAsync(DocumentType.Receipt, new DocumentInput
        {
            DocDate = D(-42),
            WarehouseId = mainId,
            Comment = "Первичная поставка от поставщика",
            Lines =
            {
                Line(jacket, 30, 2500), Line(mug, 100, 320), Line(coffee, 25, 900),
                Line(tea, 15, 650), Line(candle, 40, 450), Line(organizer, 25, 700)
            }
        }, ct);

        await PostAsync(DocumentType.Receipt, new DocumentInput
        {
            DocDate = D(-27),
            WarehouseId = mainId,
            Comment = "Плановая допоставка (цены выросли)",
            Lines =
            {
                Line(jacket, 20, 2850), Line(mug, 80, 350), Line(coffee, 20, 1050), Line(candle, 30, 470)
            }
        }, ct);

        // Оприходование новой партии идёт по дате раньше следующих поставок,
        // чтобы номера партий совпадали с хронологическим порядком документов.
        await PostAsync(DocumentType.Capitalization, new DocumentInput
        {
            DocDate = D(-17),
            WarehouseId = mainId,
            Comment = "Излишки по инвентаризации",
            Lines = { NewLotLine(coffee, 2, 1000) }
        }, ct);

        await PostAsync(DocumentType.Receipt, new DocumentInput
        {
            DocDate = D(-16),
            WarehouseId = ozonFboId,
            Comment = "Поставка на склад Ozon FBO",
            Lines = { Line(jacket, 10, 2600), Line(mug, 50, 330) }
        }, ct);

        await PostAsync(DocumentType.Receipt, new DocumentInput
        {
            DocDate = D(-12),
            WarehouseId = mainId,
            Comment = "Поставка органайзеров",
            Lines = { Line(organizer, 15, 720) }
        }, ct);

        // ---- Приходы «в пути»: не увеличивают остатки и не создают движения StockMovement,
        // показывают будущую и просроченную поставки на странице «В пути».
        await PostAsync(DocumentType.Receipt, new DocumentInput
        {
            DocDate = D(-6),
            WarehouseId = mainId,
            Kind = ReceiptKind.InTransit,
            ExpectedDeliveryDate = D(-2),
            Comment = "В пути: просроченная поставка",
            Lines = { Line(jacket, 8, 2750), Line(organizer, 20, 720) }
        }, ct);

        await PostAsync(DocumentType.Receipt, new DocumentInput
        {
            DocDate = D(-1),
            WarehouseId = mainId,
            Kind = ReceiptKind.InTransit,
            ExpectedDeliveryDate = D(6),
            Comment = "В пути: ожидаемая поставка",
            Lines = { Line(coffee, 12.5m, 1080), Line(tea, 7, 690) }
        }, ct);

        // ---- Реализации (каждая строка с собственным внешним заказом)
        await PostAsync(DocumentType.Sale, new DocumentInput
        {
            DocDate = D(-31),
            WarehouseId = mainId,
            Comment = "Продажи Ozon",
            Lines =
            {
                SaleLine(jacket, 8, 4990, Marketplace.Ozon, "OZ-ORD-1001"),
                SaleLine(mug, 25, 790, Marketplace.Ozon, "OZ-ORD-1002")
            }
        }, ct);

        await PostAsync(DocumentType.Sale, new DocumentInput
        {
            DocDate = D(-24),
            WarehouseId = mainId,
            Comment = "Продажи Ozon (бакалея)",
            Lines =
            {
                SaleLine(coffee, 12, 1590, Marketplace.Ozon, "OZ-ORD-1003"),
                SaleLine(tea, 6, 1190, Marketplace.Ozon, "OZ-ORD-1004")
            }
        }, ct);

        await PostAsync(DocumentType.Sale, new DocumentInput
        {
            DocDate = D(-19),
            WarehouseId = mainId,
            Comment = "Продажи Wildberries",
            Marketplace = Marketplace.Wildberries,
            CommissionAmount = 15867m,
            LogisticsAmount = 3200m,
            Lines =
            {
                SaleLine(jacket, 12, 5190, Marketplace.Wildberries, "WB-ORD-2001"),
                SaleLine(mug, 40, 840, Marketplace.Wildberries, "WB-ORD-2002"),
                SaleLine(candle, 10, 990, Marketplace.Wildberries, "WB-ORD-2003")
            }
        }, ct);

        await PostAsync(DocumentType.Sale, new DocumentInput
        {
            DocDate = D(-11),
            WarehouseId = mainId,
            Comment = "Смешанные продажи",
            Lines =
            {
                SaleLine(jacket, 6, 5290, Marketplace.Wildberries, "WB-ORD-2004"),
                SaleLine(mug, 20, 860, Marketplace.Wildberries, "WB-ORD-2005"),
                SaleLine(coffee, 5, 1690, Marketplace.Ozon, "OZ-ORD-1005")
            }
        }, ct);

        await PostAsync(DocumentType.Sale, new DocumentInput
        {
            DocDate = D(-4),
            WarehouseId = ozonFboId,
            Comment = "Продажи со склада Ozon FBO",
            Lines =
            {
                SaleLine(jacket, 4, 5490, Marketplace.Ozon, "OZ-ORD-1006"),
                SaleLine(mug, 18, 880, Marketplace.Ozon, "OZ-ORD-1007")
            }
        }, ct);

        // Реализация, которую затем сторнируем — показывает механику сторно.
        var reversedSaleId = await PostAsync(DocumentType.Sale, new DocumentInput
        {
            DocDate = D(-2),
            WarehouseId = mainId,
            Comment = "Ошибочная продажа — будет сторнирована",
            Lines = { SaleLine(candle, 5, 1100, Marketplace.Ozon, "OZ-ORD-1008") }
        }, ct);
        await ReverseAsync(DocumentType.Sale, reversedSaleId, ct);

        // ---- Денежные затраты: удержания площадки из реализации уже созданы при проведении,
        // плюс ручные записи (реклама за месяц, хранение FBO) и пример сторно.
        var kinds = await _expenses.GetKindsAsync(ct);
        var advertisingKindId = kinds.Single(k => k.Code == ExpenseKindCatalog.Advertising).Id;
        var storageKindId = kinds.Single(k => k.Code == ExpenseKindCatalog.Storage).Id;

        await CreateExpenseAsync(new ExpenseInput
        {
            ExpenseKindId = advertisingKindId,
            ExpenseDate = D(-15),
            Amount = 4500m,
            Marketplace = Marketplace.Ozon,
            Comment = "Реклама Ozon за месяц (без привязки к продаже)",
            DocumentNumber = "OZ-ADV-2026-01",
            Post = true
        }, ct);

        await CreateExpenseAsync(new ExpenseInput
        {
            ExpenseKindId = storageKindId,
            ExpenseDate = D(-10),
            Amount = 1800m,
            Marketplace = Marketplace.Ozon,
            WarehouseId = ozonFboId,
            Comment = "Хранение на складе Ozon FBO",
            DocumentNumber = "OZ-STOR-2026-01",
            Post = true
        }, ct);

        var reversedExpenseId = await CreateExpenseAsync(new ExpenseInput
        {
            ExpenseKindId = advertisingKindId,
            ExpenseDate = D(-6),
            Amount = 1200m,
            Marketplace = Marketplace.Wildberries,
            Comment = "Ошибочная ставка рекламы — будет сторнирована",
            Post = true
        }, ct);
        var reversedExpense = await _expenses.ReverseAsync(reversedExpenseId, ct);
        if (!reversedExpense.IsSuccess)
            throw new InvalidOperationException($"Не удалось сторнировать демо-затрату: {reversedExpense.Error}");

        // ---- Списания
        await PostAsync(DocumentType.WriteOff, new DocumentInput
        {
            DocDate = D(-21),
            WarehouseId = mainId,
            Comment = "Порча при хранении",
            WriteOffReason = WriteOffReason.Spoilage,
            Lines = { Line(coffee, 1.5m, 0), Line(mug, 3, 0) }
        }, ct);

        await PostAsync(DocumentType.WriteOff, new DocumentInput
        {
            DocDate = D(-9),
            WarehouseId = mainId,
            Comment = "Бой при транспортировке и брак",
            WriteOffReason = WriteOffReason.Damage,
            Lines = { Line(jacket, 1, 0), Line(mug, 2, 0) }
        }, ct);

        // ---- Расход без выручки
        await PostAsync(DocumentType.Issue, new DocumentInput
        {
            DocDate = D(-13),
            WarehouseId = mainId,
            Comment = "Отгрузка на площадку без факта продажи",
            Lines = { Line(mug, 5, 0) }
        }, ct);

        // ---- Оприходывание: возврат в исходную партию
        int returnLotId;
        await using (var uow = _uowFactory.Create())
        {
            var balances = await uow.Lots.GetBalancesAsync(mainId, mug, null, ct);
            returnLotId = balances.FirstOrDefault(b => b.NetConsumedQuantity > 0)?.Lot.Id
                          ?? throw new InvalidOperationException("Не найдена партия для демо-возврата.");
        }

        await PostAsync(DocumentType.Capitalization, new DocumentInput
        {
            DocDate = D(-8),
            WarehouseId = mainId,
            Comment = "Возврат покупателем в исходную партию",
            Lines =
            {
                new DocumentLineInput
                {
                    ProductId = mug, Quantity = 2, ConversionFactor = 1,
                    LotId = returnLotId, ReturnToOriginalLot = true
                }
            }
        }, ct);

        // ---- Черновик (не влияет на остатки и показатели)
        await SaveDraftAsync(DocumentType.Sale, new DocumentInput
        {
            DocDate = today,
            WarehouseId = mainId,
            Comment = "Черновик для примера — ещё не проведён",
            Lines = { SaleLine(organizer, 2, 990, Marketplace.Wildberries, "WB-ORD-DRAFT-1") }
        }, ct);
    }

    private static string BuildEan13(string twelveDigits)
    {
        var digits = twelveDigits.Length > 12 ? twelveDigits[..12] : twelveDigits.PadRight(12, '0');
        var sum = 0;
        for (var i = 0; i < 12; i++)
        {
            var d = digits[i] - '0';
            sum += i % 2 == 0 ? d : d * 3;
        }
        var check = (10 - sum % 10) % 10;
        return digits + check.ToString(CultureInfo.InvariantCulture);
    }

    private static DocumentLineInput Line(int productId, decimal quantity, decimal price) => new()
    {
        ProductId = productId,
        Quantity = quantity,
        Price = price,
        ConversionFactor = 1m
    };

    private static DocumentLineInput NewLotLine(int productId, decimal quantity, decimal price) => new()
    {
        ProductId = productId,
        Quantity = quantity,
        Price = price,
        ConversionFactor = 1m,
        ReturnToOriginalLot = false
    };

    private static DocumentLineInput SaleLine(
        int productId, decimal quantity, decimal price, Marketplace marketplace, string orderId) => new()
    {
        ProductId = productId,
        Quantity = quantity,
        Price = price,
        ConversionFactor = 1m,
        Marketplace = marketplace,
        ExternalOrderId = orderId
    };

    private async Task<int> CreateExpenseAsync(ExpenseInput input, CancellationToken ct)
    {
        var result = await _expenses.CreateAsync(input, ct);
        if (!result.IsSuccess)
            throw new InvalidOperationException($"Не удалось создать демо-затрату: {result.Error}");
        return result.Value;
    }

    private async Task<int> PostAsync(DocumentType type, DocumentInput input, CancellationToken ct)
    {
        var saved = await _documents.SaveDraftAsync(type, null, input, ct);
        if (!saved.IsSuccess)
            throw new InvalidOperationException($"Не удалось создать демо-документ {type}: {saved.Error}");

        var posted = await _posting.PostAsync(type, saved.Value, ct);
        if (!posted.IsSuccess)
            throw new InvalidOperationException($"Не удалось провести демо-документ {type}: {posted.Error}");

        return saved.Value;
    }

    private async Task SaveDraftAsync(DocumentType type, DocumentInput input, CancellationToken ct)
    {
        var saved = await _documents.SaveDraftAsync(type, null, input, ct);
        if (!saved.IsSuccess)
            throw new InvalidOperationException($"Не удалось сохранить демо-черновик {type}: {saved.Error}");
    }

    private async Task ReverseAsync(DocumentType type, int id, CancellationToken ct)
    {
        var reversed = await _posting.ReverseAsync(type, id, ct);
        if (!reversed.IsSuccess)
            throw new InvalidOperationException($"Не удалось сторнировать демо-документ {type}: {reversed.Error}");
    }

    private static async Task<int> MustAsync(Task<Wms.Application.Common.Result<int>> operation)
    {
        var result = await operation;
        if (!result.IsSuccess)
            throw new InvalidOperationException($"Ошибка начального заполнения справочников: {result.Error}");
        return result.Value;
    }
}
