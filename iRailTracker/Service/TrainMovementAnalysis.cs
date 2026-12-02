using System.Globalization;
using iRailTracker.Model;

namespace iRailTracker.Service
{
    public static class TrainMovementAnalysis
    {
        private const string TimeFormat = "HH:mm:ss";
        private static readonly TimeSpan ZeroSentinel = TimeSpan.Zero;
        private static readonly TimeSpan OneDay = TimeSpan.FromDays(1);

        /// <summary>
        /// Returns the last stop in the route whose effective time has already passed (i.e. where the
        /// train currently is, or most recently was), falling back to the first named stop if none have
        /// passed yet. Blank-name timing points are skipped. Routes that run past midnight are handled.
        /// </summary>
        public static TrainMovement? DetermineCurrentStop(IEnumerable<TrainMovement> movements, DateTime now)
        {
            var timeline = BuildTimeline(movements, now, requireCode: false, out var nowTime);
            TrainMovement? current = null;

            foreach (var (movement, time) in timeline)
            {
                if (time is { } effective && effective <= nowTime)
                    current = movement;
            }

            return current ?? timeline.FirstOrDefault().Movement;
        }

        public static string? DetermineCurrentLocation(IEnumerable<TrainMovement> movements, DateTime now) =>
            DetermineCurrentStop(movements, now)?.LocationFullName;

        /// <summary>
        /// Returns the next stop (by route order) the train hasn't reached yet - i.e. one whose
        /// departure board would still list this train as due. Used to look up the train's official,
        /// live "Late" value from that station's board rather than approximating it from movement
        /// timestamps (which can disagree with Irish Rail's own figure).
        /// </summary>
        public static TrainMovement? DetermineNextStop(IEnumerable<TrainMovement> movements, DateTime now)
        {
            var timeline = BuildTimeline(movements, now, requireCode: true, out var nowTime);

            return timeline
                .FirstOrDefault(entry => entry.Time is { } effective && effective > nowTime)
                .Movement;
        }

        /// <summary>
        /// Orders the named stops by route order and converts each to a monotonically increasing time of day
        /// (adding 24h whenever the clock wraps past midnight), then aligns "now" onto the same timeline.
        /// </summary>
        private static List<(TrainMovement Movement, TimeSpan? Time)> BuildTimeline(
            IEnumerable<TrainMovement> movements, DateTime now, bool requireCode, out TimeSpan nowTime)
        {
            var timeline = new List<(TrainMovement, TimeSpan?)>();
            TimeSpan? previous = null;
            var offset = TimeSpan.Zero;

            foreach (var movement in movements.OrderBy(m => m.LocationOrder))
            {
                if (string.IsNullOrWhiteSpace(movement.LocationFullName))
                    continue;

                // "T" rows are track timing points (e.g. HK157, "Inchicore Advance Starter"), not passenger stops.
                if (movement.LocationType == "T")
                    continue;

                if (requireCode && string.IsNullOrWhiteSpace(movement.LocationCode))
                    continue;

                var raw = GetEffectiveTime(movement);
                TimeSpan? unwrapped = null;

                if (raw is { } value)
                {
                    // A time more than 12h earlier than the previous stop means the clock wrapped past midnight.
                    if (previous is { } prev && value + offset < prev - TimeSpan.FromHours(12))
                        offset += OneDay;

                    unwrapped = value + offset;
                    previous = unwrapped;
                }

                timeline.Add((movement, unwrapped));
            }

            nowTime = now.TimeOfDay;

            var first = timeline.Select(e => e.Item2).FirstOrDefault(t => t.HasValue);
            var last = timeline.Select(e => e.Item2).LastOrDefault(t => t.HasValue);

            // The route spans midnight and "now" is already on the far side of it.
            if (first is { } start && last is { } end && end >= OneDay && nowTime < start - TimeSpan.FromHours(12))
                nowTime += OneDay;

            return timeline;
        }

        private static TimeSpan? GetEffectiveTime(TrainMovement movement)
        {
            if (TryParseTime(movement.ExpectedArrival, out var arrival) && arrival.TimeOfDay != ZeroSentinel)
                return arrival.TimeOfDay;

            if (TryParseTime(movement.ExpectedDeparture, out var departure) && departure.TimeOfDay != ZeroSentinel)
                return departure.TimeOfDay;

            return null;
        }

        private static bool TryParseTime(string value, out DateTime time) =>
            DateTime.TryParseExact(value, TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

        /// <summary>
        /// True once the train's expected arrival at its destination is more than <paramref name="grace"/> in the past.
        /// Handles services that finish just after midnight.
        /// </summary>
        public static bool HasArrivedAndDeparted(string? expectedArrival, DateTime now, TimeSpan grace)
        {
            if (!TryParseTime(expectedArrival ?? string.Empty, out var parsed))
                return false;

            var arrival = now.Date + parsed.TimeOfDay;

            // Arrival "tomorrow" relative to a late-evening check cannot already have ended;
            // arrival "yesterday" relative to an early-morning check is already over.
            if (arrival - now > TimeSpan.FromHours(12))
                arrival -= OneDay;
            else if (now - arrival > TimeSpan.FromHours(12))
                arrival += OneDay;

            return now - arrival > grace;
        }
    }
}
