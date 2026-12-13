namespace WC2;

public sealed partial class CCountry
{
    /// <summary>An optional selectable observer, distinct from an ordinary neutral
    /// nation. Never an AI target or a required opponent for victory.</summary>
    public bool IsSpectator { get; internal set; }
}
