namespace VTR.Services;

public static class BgmDucking
{
    public static bool ShouldDuck(IEnumerable<KeyValuePair<string, DateTime>> remoteActivity, DateTime now) =>
        remoteActivity.Any(a => now - a.Value < TimeSpan.FromMilliseconds(300));

    public static bool ShouldDuck(string broadcastChannel, bool localTalking, string? transmitChannel,
        IEnumerable<KeyValuePair<string, DateTime>> remoteActivity, DateTime now)
    {
        if (broadcastChannel.Length == 0) return false;
        if (localTalking && transmitChannel == broadcastChannel) return true;
        int prefixLen = broadcastChannel.Length;
        foreach (var a in remoteActivity)
        {
            if (a.Key.Length > prefixLen && a.Key[prefixLen] == '|'
                && a.Key.StartsWith(broadcastChannel, StringComparison.Ordinal)
                && now - a.Value < TimeSpan.FromMilliseconds(700))
                return true;
        }
        return false;
    }
}
