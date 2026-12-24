using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace NotificationSystem.Infrastructure.Persistence;

/// <summary>Used only by the <c>dotnet ef</c> tool. Creating a migration does not connect to a database.</summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<NotificationDbContext>
{
    public NotificationDbContext CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<NotificationDbContext>()
        .UseSqlServer(Environment.GetEnvironmentVariable("ConnectionStrings__NotificationDb") ?? "Server=design-time-only")
        .Options);
}
