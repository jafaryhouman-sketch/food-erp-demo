using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Haseb.Api.Data;

/// <summary>
/// فقط برای ابزار dotnet-ef هنگام ساخت Migration استفاده می‌شود؛
/// در اجرای واقعی برنامه نقشی ندارد و هیچ رمزی در آن نیست.
/// </summary>
public class HasebDbContextFactory : IDesignTimeDbContextFactory<HasebDbContext>
{
    public HasebDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Default")
            ?? "Host=localhost;Port=5432;Database=haseb;Username=haseb";

        var options = new DbContextOptionsBuilder<HasebDbContext>()
            .UseNpgsql(connectionString)
            .Options;

        return new HasebDbContext(options);
    }
}
