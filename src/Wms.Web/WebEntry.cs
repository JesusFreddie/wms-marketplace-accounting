using System.Globalization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.EntityFrameworkCore;
using Wms.Application.Services;
using Wms.Infrastructure;
using Wms.Infrastructure.Persistence;
using Wms.Web.Components;
using Wms.Web.Components.Shared;

namespace Wms.Web;

public static class WebEntry
{
    public static async Task RunAsync(string[] args)
    {
        var ru = CultureInfo.GetCultureInfo("ru-RU");
        CultureInfo.DefaultThreadCurrentCulture = ru;
        CultureInfo.DefaultThreadCurrentUICulture = ru;
        CultureInfo.CurrentCulture = ru;
        CultureInfo.CurrentUICulture = ru;

        var contentRoot = ResolveContentRoot();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = contentRoot
        });

        builder.Services.AddRazorComponents()
            .AddInteractiveServerComponents();
        builder.Services.AddScoped<ProductPickerService>();

        var dbPath = Path.Combine(builder.Environment.ContentRootPath, "wms.db");
        builder.Services.AddWmsInfrastructure($"Data Source={dbPath}");

        var app = builder.Build();

        app.UseStaticFiles();
        app.UseAntiforgery();

        app.MapRazorComponents<App>()
            .AddInteractiveServerRenderMode();

        using (var scope = app.Services.CreateScope())
        {
            var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<WmsDbContext>>();
            await using var db = await factory.CreateDbContextAsync();
            await db.Database.MigrateAsync();

            // Однократное заполнение SearchText для баз, созданных до появления денормализованного поиска.
            var productsToIndex = await db.Products.Where(p => p.SearchText == "").ToListAsync();
            if (productsToIndex.Count > 0)
            {
                var externalByProduct = (await db.MarketplaceSkus.AsNoTracking().ToListAsync())
                    .GroupBy(s => s.ProductId)
                    .ToDictionary(g => g.Key, g => g.Select(s => s.ExternalSku).ToList());
                foreach (var product in productsToIndex)
                {
                    product.SearchText = ProductSearchText.Build(
                        product.Sku, product.Name, product.Barcode,
                        externalByProduct.GetValueOrDefault(product.Id));
                }

                await db.SaveChangesAsync();
            }

            var seeder = scope.ServiceProvider.GetRequiredService<DemoDataSeeder>();
            await seeder.SeedAsync();
        }

        await app.RunAsync();
    }

    private static string ResolveContentRoot()
    {
        var cwd = Directory.GetCurrentDirectory();
        if (File.Exists(Path.Combine(cwd, "Wms.Web.csproj")))
            return cwd;

        var nested = Path.Combine(cwd, "src", "Wms.Web");
        if (File.Exists(Path.Combine(nested, "Wms.Web.csproj")))
            return nested;

        return AppContext.BaseDirectory;
    }
}
