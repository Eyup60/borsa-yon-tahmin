using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace BorsaTahmin.Data.Persistence;

/// <summary>
/// EF Core tasarım zamanı (dotnet ef migrations) bağlam fabrikası (ALT-09).
/// </summary>
public sealed class BorsaDbContextFactory : IDesignTimeDbContextFactory<BorsaDbContext>
{
    public BorsaDbContext CreateDbContext(string[] args)
    {
        var builder = new DbContextOptionsBuilder<BorsaDbContext>();
        builder.UseSqlite("Data Source=borsa-design.db");
        return new BorsaDbContext(builder.Options);
    }
}
