using Microsoft.Extensions.Configuration;

namespace TicketUp.SharedKernel;

/// <summary>Times are stored in UTC. This turns them into the time people see, East Africa Time by default.</summary>
public sealed class LocalTime(IConfiguration config)
{
    private readonly TimeZoneInfo _zone = TimeZoneInfo.FindSystemTimeZoneById(config["TimeZone"] ?? "Africa/Nairobi");

    public DateTime ToLocal(DateTime utc)
        => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), _zone);

    public DateOnly DayOf(DateTime utc) => DateOnly.FromDateTime(ToLocal(utc));

    /// <summary>The UTC moment when a local day starts.</summary>
    public DateTime StartOfDayUtc(DateOnly day) => TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), _zone);
}
