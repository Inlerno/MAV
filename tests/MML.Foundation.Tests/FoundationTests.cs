using Microsoft.Data.Sqlite;
using MML.Runtime;
using Xunit;

namespace MML.Foundation.Tests;

public sealed class FoundationTests
{
    [Fact]
    public void EnvironmentReportsThePinnedNativeSqliteAndClock()
    {
        var environment = FoundationProbe.Read();

        Assert.Equal("X64", environment.ProcessArchitecture);
        Assert.StartsWith(".NET 10.", environment.Framework);
        Assert.Equal("3.53.4", environment.SqliteVersion);
        Assert.False(string.IsNullOrWhiteSpace(environment.SqliteSourceId));
        Assert.True(environment.StopwatchFrequencyHz > 0);
    }

    [Fact]
    public void SqliteDistinguishesCommittedAndRolledBackSyntheticRows()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE fixture (id INTEGER PRIMARY KEY) STRICT";
        command.ExecuteNonQuery();
        command.CommandText = "INSERT INTO fixture (id) VALUES ($id)";
        var id = command.Parameters.Add("$id", SqliteType.Integer);

        using (var commit = connection.BeginTransaction())
        {
            command.Transaction = commit;
            id.Value = 1;
            command.ExecuteNonQuery();
            commit.Commit();
        }

        using (var rollback = connection.BeginTransaction())
        {
            command.Transaction = rollback;
            id.Value = 2;
            command.ExecuteNonQuery();
            rollback.Rollback();
        }

        command.Transaction = null;
        command.Parameters.Clear();
        command.CommandText = "SELECT id FROM fixture ORDER BY id";
        using var rows = command.ExecuteReader();
        Assert.True(rows.Read());
        Assert.Equal(1L, rows.GetInt64(0));
        Assert.False(rows.Read());
    }
}
