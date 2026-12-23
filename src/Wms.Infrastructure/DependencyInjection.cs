using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wms.Application.Abstractions;
using Wms.Application.Common;
using Wms.Application.Services;
using Wms.Infrastructure.Persistence;

namespace Wms.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddWmsInfrastructure(this IServiceCollection services, string connectionString)
    {
        services.AddDbContextFactory<WmsDbContext>(options => options.UseSqlite(connectionString));

        services.AddSingleton<IWmsUnitOfWorkFactory, WmsUnitOfWorkFactory>();
        services.AddSingleton<IClock, SystemClock>();

        services.AddSingleton<CatalogService>();
        services.AddSingleton<IProductSearchService, ProductSearchService>();
        services.AddSingleton<DocumentService>();
        services.AddSingleton<DocumentPostingService>();
        services.AddSingleton<DocumentQueryService>();
        services.AddSingleton<ReportService>();
        services.AddSingleton<TransitService>();
        services.AddSingleton<ExpenseService>();

        services.AddScoped<DemoDataSeeder>();

        return services;
    }
}
