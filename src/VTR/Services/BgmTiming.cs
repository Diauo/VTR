namespace VTR.Services;

public static class BgmTiming
{
    public static double Position(double now, double? startedAt, int offsetMs, bool playing, bool loop, int? durationMs)
    {
        var position = Math.Max(0, offsetMs / 1000.0 + (playing && startedAt.HasValue ? Math.Max(0, now - startedAt.Value) : 0));
        return loop && durationMs is > 0 ? position % (durationMs.Value / 1000.0) : position;
    }
}
