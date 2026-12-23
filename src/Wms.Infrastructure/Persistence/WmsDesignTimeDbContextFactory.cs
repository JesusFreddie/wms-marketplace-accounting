using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Wms.Infrastructure.Persistence;

/// <summary>Фабрика для команд `dotnet ef` (миграции создаются без запуска веб-приложения).</summary>
public sealed class WmsDesignTimeDbContextFactory : IDesignTimeDbContextFactory<WmsDbContext>
{
    public WmsDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<WmsDbContext>()
            .UseSqlite("Data Source=wms-design.db")
            .Options;
        return new WmsDbContext(options);
    }
}
