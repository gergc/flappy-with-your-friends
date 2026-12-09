using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace FlappyServer.Persistence;

public sealed class FlappyDbFactory : IDesignTimeDbContextFactory<FlappyDbContext>
{
    public FlappyDbContext CreateDbContext(string[] args) => Open(
        Environment.GetEnvironmentVariable("FLAPPY_POSTGRES")
        ?? "Host=localhost;Database=flappy;Username=flappy_app");

    internal static FlappyDbContext Open(string connectionString) => new(
        new DbContextOptionsBuilder<FlappyDbContext>().UseNpgsql(connectionString).Options);
}
