using System.Globalization;
using System.Xml.Linq;

namespace WC2.AI;

/// <summary>Presentation and dispatch limits, independent of AI search policy.
/// Reloaded on entering a battle, never serialized into scenario/save policy.</summary>
internal sealed record AiExecutionSettings
{
    internal int NormalMaxSteps { get; init; } = 16;
    internal double NormalMilliseconds { get; init; } = 6;
    internal int SkipMaxSteps { get; init; } = 1024;
    internal double SkipMilliseconds { get; init; } = 16;
    internal double NormalTimeScale { get; init; } = 1.5;
    internal double NormalDraftTimeScale { get; init; } = 3;

    internal static AiExecutionSettings Parse(XElement root)
    {
        if (root?.Name != "ai-execution") throw new InvalidDataException("Expected ai-execution root");
        var result = new AiExecutionSettings();
        foreach (var attribute in root.Attributes())
        {
            double value = double.Parse(attribute.Value, CultureInfo.InvariantCulture);
            result = attribute.Name.LocalName switch
            {
                "normal-max-steps" => result with { NormalMaxSteps = Integer(value, 1, 128) },
                "normal-milliseconds" => result with { NormalMilliseconds = Number(value, .1, 16) },
                "skip-max-steps" => result with { SkipMaxSteps = Integer(value, 1, 4096) },
                "skip-milliseconds" => result with { SkipMilliseconds = Number(value, .1, 32) },
                "normal-time-scale" => result with { NormalTimeScale = Number(value, .25, 4) },
                "normal-draft-time-scale" => result with { NormalDraftTimeScale = Number(value, 1, 8) },
                _ => throw new InvalidDataException("Unknown AI execution option: " + attribute.Name)
            };
        }
        return result;
    }

    private static double Number(double value, double min, double max) =>
        double.IsFinite(value) && value >= min && value <= max ? value
            : throw new InvalidDataException($"AI execution value must be {min}..{max}");

    private static int Integer(double value, int min, int max) =>
        value == Math.Truncate(value) ? (int)Number(value, min, max)
            : throw new InvalidDataException("AI execution step limit must be an integer");

    internal static AiExecutionSettings Load()
    {
        string local = GetDocumentPath("ai-execution.xml");
        string path = File.Exists(local) ? local : GetPath("asset://ai/execution.xml");
        try { return File.Exists(path) ? Parse(XDocument.Load(path).Root) : new(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException
            or InvalidDataException or FormatException or OverflowException)
        {
            Log("AI execution settings ignored: " + ex.Message);
            return new();
        }
    }
}

/// <summary>One UI frame's dispatch allowance. Time limits are cooperative;
/// a single game action or rule query cannot be preempted in the middle.</summary>
internal sealed class AiExecutionFrame(AiExecutionSettings settings, CCountry actor, int turn, bool skip)
{
    internal int Steps { get; private set; }
    internal void DidStep() => Steps++;

    internal bool CanContinue(CCountry current, int currentTurn, bool currentSkip,
        bool automatic, bool ready, bool workerRunnable, double elapsedMilliseconds) =>
        current == actor && current != null && currentTurn == turn && currentSkip == skip
        && automatic && ready && workerRunnable
        && Steps < (skip ? settings.SkipMaxSteps : settings.NormalMaxSteps)
        && elapsedMilliseconds < (skip ? settings.SkipMilliseconds : settings.NormalMilliseconds);
}
