namespace MML.Core;

/// <summary>Toolchain observations for an environment check, independent of support status.</summary>
public sealed record FoundationEnvironment(
    string OperatingSystemVersion,
    string OperatingSystemArchitecture,
    string ProcessArchitecture,
    string Framework,
    long StopwatchFrequencyHz,
    string SqliteVersion,
    string SqliteSourceId);
