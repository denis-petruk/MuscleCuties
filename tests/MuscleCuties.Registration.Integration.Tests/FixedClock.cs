namespace MuscleCuties.Registration.Integration.Tests;

/// <summary>A pinned UTC clock shared by the integration tests, so no date they sample can move while they run.</summary>
internal sealed class FixedClock : TimeProvider
{
    private readonly DateTimeOffset _now;

    public FixedClock(DateTimeOffset now) => _now = now;

    /// <summary>Pins the clock to a <see cref="DateTime"/>; its kind is treated as UTC.</summary>
    public FixedClock(DateTime utc) : this(new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)))
    {
    }

    public override DateTimeOffset GetUtcNow() => _now;
}

/// <summary>A clock whose first read is before UTC midnight and every later read is after it, so a second
/// sample inside one operation would land on a different calendar day.</summary>
internal sealed class SteppingClock(params DateTimeOffset[] instants) : TimeProvider
{
    private int _reads;

    public int Reads => _reads;

    public override DateTimeOffset GetUtcNow() =>
        instants[Math.Min(_reads++, instants.Length - 1)];
}
