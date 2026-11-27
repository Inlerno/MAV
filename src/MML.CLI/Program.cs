using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using MML.Runtime;
using MML.Runtime.Synthetic;

if (args is ["l1-fixture", "--seed", var seedText, "--output", var output])
{
    if (!uint.TryParse(seedText, NumberStyles.None, CultureInfo.InvariantCulture, out var seed) ||
        string.IsNullOrWhiteSpace(output))
    {
        return WriteResult("l1-fixture", 2, null, "usage");
    }

    using var cancellation = new CancellationTokenSource();
    Console.CancelKeyPress += Cancel;
    try
    {
        var result = SyntheticFixture.Write(output, seed, cancellation.Token);
        return WriteResult("l1-fixture", 0, result, null);
    }
    catch (OperationCanceledException)
    {
        return WriteResult("l1-fixture", 7, null, "cancelled");
    }
    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException
        or NotSupportedException or JsonException)
    {
        return WriteResult("l1-fixture", 4, null, "fixture_write_failed");
    }
    finally
    {
        Console.CancelKeyPress -= Cancel;
    }

    void Cancel(object? sender, ConsoleCancelEventArgs eventArgs)
    {
        eventArgs.Cancel = true;
        cancellation.Cancel();
    }
}

if (args is not (["environment"] or ["environment", "--format", "json"]))
{
    Console.Error.WriteLine("Usage: mml environment [--format json]");
    Console.Error.WriteLine("       mml l1-fixture --seed <uint32> --output <new-directory>");
    return WriteResult("invalid_command", 2, null, "usage");
}

try
{
    return WriteResult("environment", 0, FoundationProbe.Read(), null);
}
catch (Exception exception) when (exception is SqliteException or TypeInitializationException
    or DllNotFoundException or BadImageFormatException or EntryPointNotFoundException
    or InvalidOperationException)
{
    return WriteResult("environment", 4, null, "environment_probe_failed");
}

static int WriteResult(string command, int code, object? details, string? error)
{
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        protocol_version = 1,
        command,
        result = code == 0 ? "ok" : "error",
        status = code == 0 ? "OK" : "ERROR",
        code,
        error,
        details
    }, JsonSerializerOptions.Web));
    return code;
}
