namespace WC2;

/// <summary>Pure commander notices may overlap the current automatic turn.
/// A second notice/story event queues and stops progress until acknowledged.
/// Turn/country changes are hard boundaries; no game action is run here.</summary>
internal sealed class AutomaticNotificationQueue
{
    internal readonly record struct Notice(string Text, string Commander, bool Left, bool Informational);
    private readonly Queue<Notice> pending = new();
    private CCountry actor;
    private int turn;
    internal bool Active { get; private set; }
    private bool informational;

    internal bool Enqueue(Notice notice, CCountry current, int currentTurn)
    {
        if (Active) { pending.Enqueue(notice); return false; }
        Active = true;
        informational = notice.Informational;
        actor = current; turn = currentTurn;
        return true;
    }

    internal bool CanAdvance(CCountry current, int currentTurn, bool automatic) =>
        Active && informational && pending.Count == 0 && automatic && current == actor && currentTurn == turn;

    internal bool Acknowledge(out Notice next)
    {
        Active = false;
        if (!pending.TryDequeue(out next)) return false;
        Active = true;
        informational = next.Informational;
        return true;
    }

    internal void Clear() { pending.Clear(); Active = false; actor = null; }
}
