namespace EchoMonitorBot;

/// <summary>
/// Checks an interaction before it is dispatched (issue #44, L2). Discord marks button clicks as type 3; one without a
/// custom ID cannot be routed, and the handlers would dereference it. Such an event is answered and dropped.
/// </summary>
public static class InteractionGuard
{
    public const int MessageComponent = 3;

    public const string MalformedButtonReply = "This button could not be read. Run the command again.";

    public static bool IsMalformedButton(int type, string? customId)
        => type == MessageComponent && string.IsNullOrWhiteSpace(customId);
}
