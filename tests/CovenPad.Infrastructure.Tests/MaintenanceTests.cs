using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using CovenPad.Infrastructure.Storage;
using CovenPad.Infrastructure.Windows;
using NSubstitute;

namespace CovenPad.Infrastructure.Tests;

public sealed class MaintenanceTests
{
    [Fact]
    public async Task HealthCheckOnlyAcceptsAnExistingInitializedDatabase()
    {
        using var database = new TemporaryDatabase();
        var factory = database.Factory;
        Assert.False(factory.CheckHealth());
        Assert.False(File.Exists(factory.DatabasePath));
        await DatabaseInitializer.InitializeAsync(factory);
        Assert.True(factory.CheckHealth());
        using var db = factory.CreateConnection();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "DROP TABLE TimerState;";
        cmd.ExecuteNonQuery();
        Assert.False(factory.CheckHealth());
    }

    [Fact]
    public async Task RecentIndexIsAddedToExistingV2AndAvoidsSorting()
    {
        using var database = new TemporaryDatabase();
        var factory = database.Factory;
        DatabaseInitializer.Initialize(factory);
        using (var old = factory.CreateConnection())
        using (var legacy = old.CreateCommand())
        {
            legacy.CommandText = "DROP INDEX IX_Transfers_DeviceRecent; CREATE INDEX IX_Transfers_DeviceId ON Transfers(DeviceId);";
            legacy.ExecuteNonQuery();
        }
        await DatabaseInitializer.InitializeAsync(factory);
        using var db = factory.CreateConnection();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            EXPLAIN QUERY PLAN SELECT * FROM Transfers WHERE DeviceId = $device AND ($direction IS NULL OR Direction = $direction)
            ORDER BY State IN ('Completed','Cancelled','Failed'), CreatedAt DESC LIMIT 100;
            """;
        cmd.Parameters.AddWithValue("$device", "phone");
        cmd.Parameters.AddWithValue("$direction", DBNull.Value);
        using var reader = cmd.ExecuteReader();
        var plan = new List<string>();
        while (reader.Read()) plan.Add(reader.GetString(3));
        Assert.Contains(plan, step => step.Contains("IX_Transfers_DeviceRecent"));
        Assert.DoesNotContain(plan, step => step.Contains("TEMP B-TREE"));
    }

    [Fact]
    public async Task StartupFollowsExplicitSaveAndRollsBackOnFailure()
    {
        var repository = Substitute.For<ISettingsRepository>();
        var startup = Substitute.For<IStartupRegistration>();
        var settings = new AppSettings { AutoStart = true };
        await StartupRegistration.SaveSettingsAsync(repository, startup, settings);
        Assert.True(startup.Enabled);
        settings.AutoStart = false;
        repository.SaveAsync(settings).Returns(Task.FromException(new IOException("test")));
        await Assert.ThrowsAsync<IOException>(() => StartupRegistration.SaveSettingsAsync(repository, startup, settings));
        Assert.True(startup.Enabled);
        repository.SaveAsync(settings).Returns(Task.CompletedTask);
        await StartupRegistration.SaveSettingsAsync(repository, startup, settings);
        Assert.False(startup.Enabled);
    }
}
