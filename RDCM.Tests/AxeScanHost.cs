using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using RDCM;

/// <summary>
/// L7 (decision D2), hosted runner only (Program.cs --axe-surfaces, run by .github/scripts/Test-RdcmAxeWindows.ps1). Shows
/// RDCM's main window with the demo workspace's fictional profiles, then each production dialog from
/// <see cref="DialogTemplateChecks.Dialogs"/> with synthetic data, one window at a time. For each it writes "NN.ready" to the
/// signal folder and keeps the dispatcher pumping, so the Axe.Windows CLI's UI Automation requests are answered, until the
/// script writes "NN.done". Only that window is visible in this process while it is scanned. No Remote Desktop host.
/// </summary>
internal static class AxeScanHost
{
    private static readonly TimeSpan ScanLimit = TimeSpan.FromMinutes(3);

    public static void Run(string signals)
    {
        Directory.CreateDirectory(signals);
        ThemeManager.Apply("System");
        using var demo = DemoWorkspace.Create();
        var folder = Directory.CreateTempSubdirectory("rdcm-axe-");
        try
        {
            var surfaces = DialogTemplateChecks.Dialogs(folder.FullName).Prepend(("Main window", demo.OpenWindow)).ToArray();
            for (var index = 0; index < surfaces.Length; index++) Hold(signals, index, surfaces[index].Name, surfaces[index].Create);
            File.WriteAllText(Path.Combine(signals, "finished"), surfaces.Length.ToString(CultureInfo.InvariantCulture));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static void Hold(string signals, int index, string name, Func<Window> create)
    {
        var window = create();
        try
        {
            window.Show();
            window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, window.UpdateLayout);
            var visible = Application.Current.Windows.Cast<Window>().Where(open => open.IsVisible).ToArray();
            if (visible.Length != 1 || !ReferenceEquals(visible[0], window))
                throw new InvalidOperationException($"{name}: {visible.Length} visible windows, so a process scan wouldn't be this surface alone");

            var stem = Path.Combine(signals, index.ToString("D2", CultureInfo.InvariantCulture));
            File.WriteAllText(stem + ".tmp", $"{new WindowInteropHelper(window).Handle}\t{name}\t{window.Title}");
            File.Move(stem + ".tmp", stem + ".ready");
            Console.WriteLine($"SURFACE {index:D2} {name}: shown, waiting for the scan");
            if (!PumpUntil(window.Dispatcher, stem + ".done"))
                throw new TimeoutException($"{name}: the scan didn't finish within {ScanLimit.TotalMinutes} minutes");
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Runs the dispatcher (input, rendering and UI Automation requests) until the file exists or the limit passes.</summary>
    private static bool PumpUntil(Dispatcher dispatcher, string path)
    {
        var clock = Stopwatch.StartNew();
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background,
            (_, _) => frame.Continue = !File.Exists(path) && clock.Elapsed < ScanLimit, dispatcher);
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
        return File.Exists(path);
    }
}
