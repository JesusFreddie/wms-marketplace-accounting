using Wms.Application.Models;
using Wms.Domain.Enums;
using Wms.Infrastructure.Persistence;

namespace Wms.Tests;

public class SeederTests
{
    [Fact]
    public async Task DemoSeeder_PopulatesConsistentDemoData_AndIsIdempotent()
    {
        await using var host = new WmsTestHost();

        var seeder = new DemoDataSeeder(host.Catalog, host.Documents, host.Posting, host.UowFactory, host.Clock);
        await seeder.SeedAsync();

        Assert.Equal(4, (await host.Catalog.GetUnitsAsync()).Count);
        Assert.Equal(4, (await host.Catalog.GetWarehousesAsync()).Count);
        var products = await host.Catalog.GetProductsAsync();
        Assert.InRange(products.Count, 300, 500);
        Assert.Equal(306, products.Count);
        Assert.Equal(475, (await host.Catalog.GetMarketplaceSkusAsync()).Count);

        // В базе есть проведённые, сторнированная и черновая реализации.
        var sales = await host.Queries.GetListAsync(DocumentType.Sale);
        Assert.Contains(sales, s => s.Status == DocumentStatus.Posted && !s.IsReversed);
        Assert.Contains(sales, s => s.IsReversed);
        Assert.Contains(sales, s => s.Status == DocumentStatus.Draft);

        var today = DateOnly.FromDateTime(host.Clock.UtcNow.UtcDateTime);
        var dashboard = await host.DashboardAsync(today.AddDays(-29), today);
        Assert.True(dashboard.Revenue > 0m);
        Assert.True(dashboard.Cogs > 0m);
        Assert.True(dashboard.GrossProfit > 0m);
        Assert.True(dashboard.InventoryValue > 0m);
        Assert.True(dashboard.WriteOffCost > 0m);
        Assert.True(dashboard.ReceiptAmount > 0m);
        Assert.NotEmpty(dashboard.Chart);

        // Сверка дашборда с детализациями.
        var revenueDrill = await host.DrillAsync(DrilldownMetrics.Revenue, today.AddDays(-29), today);
        var cogsDrill = await host.DrillAsync(DrilldownMetrics.Cogs, today.AddDays(-29), today);
        Assert.Equal(dashboard.Revenue, revenueDrill.Total);
        Assert.Equal(dashboard.Cogs, cogsDrill.Total);

        // Регистр и партии согласованы.
        var stock = await host.Reports.GetStockAsync();
        Assert.Equal(dashboard.InventoryValue, stock.Sum(s => s.Amount));
        Assert.Equal(dashboard.InventoryQuantity, stock.Sum(s => s.Quantity));
        var lots = await host.Reports.GetLotsAsync(onlyAvailable: false);
        Assert.NotEmpty(lots);
        Assert.Equal(dashboard.InventoryValue, lots.Sum(l => l.Amount));
        Assert.Equal(dashboard.InventoryQuantity, lots.Sum(l => l.Quantity));
        Assert.All(lots, l => Assert.True(l.Quantity >= 0m));

        // Повторный запуск сидера ничего не дублирует.
        await seeder.SeedAsync();
        Assert.Equal(4, (await host.Catalog.GetWarehousesAsync()).Count);
        Assert.Equal(306, (await host.Catalog.GetProductsAsync()).Count);
        Assert.Equal(sales.Count, (await host.Queries.GetListAsync(DocumentType.Sale)).Count);
    }
}
