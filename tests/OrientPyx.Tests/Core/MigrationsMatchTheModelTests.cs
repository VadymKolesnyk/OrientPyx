using Microsoft.EntityFrameworkCore;
using OrientPyx.DataAccess.Persistence;

namespace OrientPyx.Tests.Core;

/// <summary>Every entity change has its migration: an event.db / app.db opened by the app gets exactly the model's tables.</summary>
public sealed class MigrationsMatchTheModelTests
{
    [Fact]
    public void EventDatabase()
    {
        using var db = new EventDbContext(new DbContextOptionsBuilder<EventDbContext>().UseSqlite("Data Source=:memory:").Options);
        Assert.False(db.Database.HasPendingModelChanges());
    }

    [Fact]
    public void AppDatabase()
    {
        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite("Data Source=:memory:").Options);
        Assert.False(db.Database.HasPendingModelChanges());
    }
}
