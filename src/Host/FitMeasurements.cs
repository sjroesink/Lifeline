using Fit = Dynastream.Fit;

namespace Life;

static class FitMeasurements
{
    internal static List<Point> Read(Stream stream, CancellationToken ct)
    {
        var decoder = new Fit.Decode();
        if (!decoder.IsFIT(stream) || !decoder.CheckIntegrity(stream))
            throw new InvalidDataException("Invalid FIT header or checksum.");
        stream.Position = 0;
        var points = new List<Point>();
        var sessions = new List<Fit.SessionMesg>();
        Fit.File? fileType = null;
        uint? previousTime = null;
        decoder.MesgEvent += (_, args) =>
        {
            ct.ThrowIfCancellationRequested();
            var message = args.mesg;
            if (message.Num == Fit.MesgNum.FileId)
                fileType = new Fit.FileIdMesg(message).GetType();
            if (fileType == Fit.File.Activity && message.Num == Fit.MesgNum.Session)
                sessions.Add(new Fit.SessionMesg(message));
            if (
                fileType is Fit.File.MonitoringA or Fit.File.MonitoringB or Fit.File.MonitoringDaily
            )
            {
                if (message.GetFieldValue("timestamp") is IConvertible timestamp)
                    previousTime = timestamp.ToUInt32(System.Globalization.CultureInfo.InvariantCulture);
                if (message.Num != Fit.MesgNum.Monitoring)
                    return;
                var sample = new Fit.MonitoringMesg(message);
                var instant = sample.GetTimestamp();
                if (instant != null)
                    previousTime = instant.GetTimeStamp();
                if (
                    instant == null
                    && previousTime is uint anchor
                    && sample.GetTimestamp16() is ushort low
                )
                {
                    previousTime = anchor + ((low - (anchor & 0xffff)) & 0xffff);
                    instant = new Fit.DateTime(previousTime.Value);
                }
                if (instant == null)
                    return;
                var time = Utc(instant);
                if (sample.GetHeartRate() is > 0 and var bpm)
                    points.Add(new("heart.sample", time, bpm, null, "bpm"));
                if (
                    sample.GetActivityType() is Fit.ActivityType.Walking or Fit.ActivityType.Running
                    && sample.GetSteps() is uint steps
                )
                    points.Add(
                        new(
                            "monitoring.steps."
                                + sample.GetActivityType()!.Value.ToString().ToLowerInvariant(),
                            time,
                            steps,
                            null,
                            "steps"
                        )
                    );
            }
            if (points.Count > 250_000 || sessions.Count > 1000)
                throw new InvalidDataException("FIT record limit exceeded.");
        };
        if (!decoder.Read(stream))
            throw new InvalidDataException("Unable to decode FIT data.");
        if (sessions.Count > 0 && sessions.All(s => s.GetStartTime() != null))
        {
            // A multisport recording represents one activity with several consecutive sessions.
            var start = sessions.Min(s => Utc(s.GetStartTime()));
            var sports = sessions
                .Select(s => s.GetSport()?.ToString())
                .Where(s => s != null)
                .Distinct();
            points.Add(new("activity", start, null, string.Join(" / ", sports), ""));
            if (sessions.All(s => s.GetTotalTimerTime().HasValue))
                points.Add(
                    new(
                        "activity.duration",
                        start,
                        sessions.Sum(s => (double)s.GetTotalTimerTime()!.Value),
                        null,
                        "s"
                    )
                );
            if (sessions.All(s => s.GetTotalDistance().HasValue))
                points.Add(
                    new(
                        "activity.distance",
                        start,
                        sessions.Sum(s => (double)s.GetTotalDistance()!.Value),
                        null,
                        "m"
                    )
                );
        }
        return points;
    }

    static DateTime Utc(Fit.DateTime time) =>
        DateTime.SpecifyKind(time.GetDateTime(), DateTimeKind.Utc);
}
