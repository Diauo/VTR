namespace VTR.Services;

public static class BgmDucking
{
    public static bool ShouldDuck(IEnumerable<KeyValuePair<string, DateTime>> remoteActivity, DateTime now) =>
        remoteActivity.Any(a => now - a.Value < TimeSpan.FromMilliseconds(300));

    public static bool ShouldDuck(string broadcastChannel, bool localTalking, string? transmitChannel,
        IEnumerable<KeyValuePair<string, DateTime>> remoteActivity, DateTime now) =>
        broadcastChannel.Length > 0 && ((localTalking && transmitChannel == broadcastChannel) ||
        remoteActivity.Any(a => a.Key.StartsWith(broadcastChannel + "|", StringComparison.Ordinal) &&
            now - a.Value < TimeSpan.FromMilliseconds(700)));
}
