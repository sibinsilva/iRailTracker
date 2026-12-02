using iRailTracker.Model;
using iRailTracker.Service;

namespace iRailTracker.UnitTests.Service;

public class TrainMovementMidnightTests
{
    private static TrainMovement Stop(int order, string name, string arrival, string type = "S") =>
        new()
        {
            LocationOrder = order,
            LocationFullName = name,
            LocationCode = name[..3].ToUpperInvariant(),
            LocationType = type,
            ExpectedArrival = arrival
        };

    private static List<TrainMovement> LateNightRoute() =>
    [
        Stop(1, "Bray", "23:30:00", "O"),
        Stop(2, "Dalkey", "23:50:00"),
        Stop(3, "Howth", "00:20:00", "D"),
    ];

    [Fact]
    public void DetermineCurrentStop_AfterMidnight_PicksStopOnTheFarSideOfMidnight()
    {
        var now = new DateTime(2026, 12, 3, 0, 10, 0);

        var result = TrainMovementAnalysis.DetermineCurrentLocation(LateNightRoute(), now);

        Assert.Equal("Dalkey", result);
    }

    [Fact]
    public void DetermineNextStop_AfterMidnight_ReturnsDestination()
    {
        var now = new DateTime(2026, 12, 3, 0, 10, 0);

        var result = TrainMovementAnalysis.DetermineNextStop(LateNightRoute(), now);

        Assert.Equal("Howth", result?.LocationFullName);
    }

    [Fact]
    public void DetermineNextStop_BeforeMidnight_ReturnsFollowingStop()
    {
        var now = new DateTime(2026, 12, 2, 23, 40, 0);

        var result = TrainMovementAnalysis.DetermineNextStop(LateNightRoute(), now);

        Assert.Equal("Dalkey", result?.LocationFullName);
    }

    [Fact]
    public void HasArrivedAndDeparted_ArrivalJustAfterMidnight_NotEndedAt2358()
    {
        var now = new DateTime(2026, 12, 2, 23, 58, 0);

        Assert.False(TrainMovementAnalysis.HasArrivedAndDeparted("00:10:00", now, TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void HasArrivedAndDeparted_ArrivalBeforeMidnight_EndedAt0020()
    {
        var now = new DateTime(2026, 12, 3, 0, 20, 0);

        Assert.True(TrainMovementAnalysis.HasArrivedAndDeparted("23:58:00", now, TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void HasArrivedAndDeparted_WithinGracePeriod_IsNotEnded()
    {
        var now = new DateTime(2026, 12, 2, 14, 3, 0);

        Assert.False(TrainMovementAnalysis.HasArrivedAndDeparted("14:00:00", now, TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void HasArrivedAndDeparted_UnparseableTime_IsNotEnded()
    {
        Assert.False(TrainMovementAnalysis.HasArrivedAndDeparted("", DateTime.Now, TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void DetermineCurrentStop_IgnoresNamedTimingPoints()
    {
        var movements = new List<TrainMovement>
        {
            Stop(1, "Dublin Heuston", "13:00:00", "O"),
            Stop(2, "HK101", "13:05:00", "T"),
            Stop(3, "Hazelhatch", "13:15:00"),
            Stop(4, "HK157", "13:20:00", "T"),
            Stop(5, "Sallins", "13:30:00"),
            Stop(6, "Newbridge", "13:45:00", "D"),
        };

        var now = new DateTime(2026, 12, 2, 13, 22, 0);

        Assert.Equal("Hazelhatch", TrainMovementAnalysis.DetermineCurrentLocation(movements, now));
        Assert.Equal("Sallins", TrainMovementAnalysis.DetermineNextStop(movements, now)?.LocationFullName);
    }
}
