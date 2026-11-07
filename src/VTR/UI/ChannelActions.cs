namespace VTR.UI;

// Shared by painting and activation so a stale click cannot bypass current state.
internal readonly record struct ChannelActions(bool Connected, bool Busy, bool Speaking,
    bool Joined, bool Current, bool CanListen, bool CanTransmit)
{
    public bool Enabled(string operation) => Connected && !Busy && !Speaking && (operation switch
    {
        "join" => CanListen && !Joined,
        "leave" => Joined,
        "select" => CanTransmit && !Current,
        _ => false
    });
}
