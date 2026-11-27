using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;
using MML.Core;

namespace MML.Runtime;

public static class FoundationProbe
{
    public static FoundationEnvironment Read()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT sqlite_version(), sqlite_source_id()";
        using var values = command.ExecuteReader();
        if (!values.Read())
        {
            throw new InvalidOperationException("SQLite did not return its runtime identity.");
        }

        return new FoundationEnvironment(
            Environment.OSVersion.Version.ToString(),
            RuntimeInformation.OSArchitecture.ToString(),
            RuntimeInformation.ProcessArchitecture.ToString(),
            RuntimeInformation.FrameworkDescription,
            Stopwatch.Frequency,
            values.GetString(0),
            values.GetString(1));
    }
}
