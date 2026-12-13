using System.Xml.Linq;
using WC2.AI;

namespace WC2;

internal static class AiExecutionSelfTest
{
    internal static int Run()
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("AI execution: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        var profile = AiExecutionSettings.Parse(XElement.Parse(
            "<ai-execution normal-max-steps='3' normal-milliseconds='4' skip-max-steps='8' skip-milliseconds='10' normal-time-scale='1.5'/>"));
        var actor = new CCountry();
        var normal = new AiExecutionFrame(profile, actor, 2, false);
        normal.DidStep();
        Check(normal.CanContinue(actor, 2, false, true, true, true, 1),
            "normal mode permits another ready logic step within the same rendered frame");
        Check(!normal.CanContinue(actor, 2, false, true, false, true, 1),
            "normal mode yields instead of advancing a pending animation with extra time");
        Check(!normal.CanContinue(actor, 2, false, true, true, false, 1),
            "an unfinished worker yields immediately instead of busy-polling");
        Check(!normal.CanContinue(actor, 2, false, false, true, true, 1),
            "manual play never enters the automatic logic pump");
        Check(!normal.CanContinue(new CCountry(), 2, false, true, true, true, 1)
            && !normal.CanContinue(actor, 3, false, true, true, true, 1)
            && !normal.CanContinue(actor, 2, true, true, true, true, 1),
            "country, turn and mode changes end the current frame allowance");
        Check(!normal.CanContinue(actor, 2, false, true, true, true, 4),
            "normal-mode execution yields at its configured wall-time budget");
        normal.DidStep(); normal.DidStep();
        Check(!normal.CanContinue(actor, 2, false, true, true, true, 1),
            "the configured per-frame step cap limits zero-time instant actions");
        var skip = new AiExecutionFrame(profile, actor, 2, true);
        for (int i = 0; i < 7; i++) skip.DidStep();
        Check(skip.CanContinue(actor, 2, true, true, true, true, 9),
            "skip mode uses its own larger dispatch and time allowance");
        skip.DidStep();
        Check(!skip.CanContinue(actor, 2, true, true, true, true, 9),
            "skip mode also stops at its step cap");
        var one = new AiExecutionFrame(profile with { NormalMaxSteps = 1 }, actor, 2, false);
        one.DidStep();
        Check(!one.CanContinue(actor, 2, false, true, true, true, 0),
            "normal-mode multi-step execution can be disabled through XML");
        foreach (string value in new[] { "normal-max-steps='0'", "normal-max-steps='1.5'",
            "skip-milliseconds='NaN'", "normal-time-scale='99'", "typo='1'" })
        {
            bool rejected = false;
            try { _ = AiExecutionSettings.Parse(XElement.Parse("<ai-execution " + value + "/>")); }
            catch (InvalidDataException) { rejected = true; }
            Check(rejected, "execution configuration rejects invalid option " + value);
        }
        return checks;
    }
}
