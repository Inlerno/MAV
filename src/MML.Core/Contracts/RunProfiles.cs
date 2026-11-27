namespace MML.Core.Contracts;

public sealed record SyntheticProfile(string Name, int EventsPerSecond, int ActiveDurationSeconds)
{
    public long NominalEventCount => (long)EventsPerSecond * ActiveDurationSeconds;
}

public static class RunProfiles
{
    public static SyntheticProfile Baseline { get; } = new("baseline", 1_000, 3_600);
    public static SyntheticProfile Extended { get; } = new("extended", 8_000, 600);
}
