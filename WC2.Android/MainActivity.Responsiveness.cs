using Android.OS;
using System.Diagnostics;

namespace WC2;

public partial class MainActivity
{
    private Handler responsivenessHandler;
    private Timer responsivenessTimer;
    private volatile bool responsivenessForeground;
    private long uiProbeSentAt;
    private long lastStallReport;
    private string responsivenessPath;

    /// <summary>
    /// One outstanding UI heartbeat at most. A background timer records stalls before Android's
    /// five-second input timeout, even when the UI cannot execute another logging callback.
    /// No scene objects are read from this thread.
    /// </summary>
    private void StartResponsivenessMonitor()
    {
        // App-specific external storage needs no broad storage permission and remains
        // readable through adb on release builds (run-as cannot read private files).
        string diagnostics=GetExternalFilesDir(null)?.AbsolutePath??FilesDir.AbsolutePath;
        responsivenessPath = Path.Combine(diagnostics, "responsiveness.log");
        if (File.Exists(responsivenessPath) && new FileInfo(responsivenessPath).Length > 512 * 1024)
            File.Move(responsivenessPath, responsivenessPath + ".previous", true);
        responsivenessHandler = new Handler(Looper.MainLooper);
        responsivenessTimer = new Timer(_ => ProbeResponsiveness(), null, 1000, 1000);
    }

    private void ProbeResponsiveness()
    {
        if (!responsivenessForeground) return;
        long now = Stopwatch.GetTimestamp();
        long sent = Interlocked.CompareExchange(ref uiProbeSentAt, now, 0);
        if (sent == 0)
        {
            responsivenessHandler.Post(() => Interlocked.Exchange(ref uiProbeSentAt, 0));
            return;
        }
        double uiSeconds = Stopwatch.GetElapsedTime(sent, now).TotalSeconds;
        if (uiSeconds < 2 || Stopwatch.GetElapsedTime(lastStallReport, now).TotalSeconds < 5) return;
        lastStallReport = now;
        string message = $"{DateTimeOffset.Now:O} UI stalled {uiSeconds:F1}s; " +
            $"state={WC2Game.HostStateName}; stage={WC2Game.HostWorkStage}; " +
            $"stageAge={Stopwatch.GetElapsedTime(Volatile.Read(ref WC2Game.HostWorkStartedAt), now).TotalSeconds:F1}s; " +
            $"touches={WC2Game.HostTouches.Count}; managedMB={GC.GetTotalMemory(false) / 1048576}";
        Android.Util.Log.Warn("WC2.Responsiveness", message);
        // Keep diagnostics bounded. This is background-only IO, never an input/frame callback.
        try
        {
            if (File.Exists(responsivenessPath) && new FileInfo(responsivenessPath).Length > 512 * 1024)
                File.Move(responsivenessPath, responsivenessPath + ".previous", true);
            File.AppendAllText(responsivenessPath, message + System.Environment.NewLine);
        }
        catch (Exception ex) { Android.Util.Log.Warn("WC2.Responsiveness", ex.Message); }
    }

    private void StopResponsivenessMonitor()
    {
        responsivenessForeground = false;
        responsivenessTimer?.Dispose();
        // Do not dispose the handler here: an already running timer may still post its last probe.
    }
}
