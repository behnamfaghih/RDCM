using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Windows.Forms;

/// <summary>
/// Phase 11, hosted lab only: a window inside the lab's own throwaway remote session. It writes the name of each key that
/// reaches it to a file on the runner, so a scenario can count which keys the remote computer got, and draws changing noise
/// while asked to, so that the link has something to carry. It isn't used on the owner's test servers.
/// </summary>
internal static class LabRemoteWindow
{
    private const string TaskName = "rdcm-lab-remote-window";
    private const string MarkerName = "rdcm-lab.txt";
    private const string KeysName = "keys.log";
    private const string TrafficName = "traffic.txt";
    private static readonly string Folder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "rdcm-lab");

    /// <summary>Only the hosted lab has the throwaway session this window belongs in.</summary>
    public static bool Available =>
        Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
        Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted";

    public static bool Started { get; private set; }

    /// <summary>The PowerShell that starts the window in the signed-in session of <paramref name="user"/>, without a password.</summary>
    private static string StartScript(string user, string program) =>
        $"$a = New-ScheduledTaskAction -Execute '{program}' -Argument '--lab-remote-window'; " +
        $"$p = New-ScheduledTaskPrincipal -UserId '{user}' -LogonType Interactive; " +
        $"Register-ScheduledTask -TaskName {TaskName} -Action $a -Principal $p -Force | Out-Null; Start-ScheduledTask -TaskName {TaskName}";

    /// <summary>Starts the window once per run. Call it while the lab account is signed in.</summary>
    public static string Start(string user)
    {
        if (!Available) return "not available outside the hosted lab";
        if (Started) return "already running";
        var programs = Path.Combine(Folder, "bin");
        if (!Directory.Exists(programs))
        {
            foreach (var file in Directory.EnumerateFiles(AppContext.BaseDirectory, "*", SearchOption.AllDirectories))
            {
                var copy = Path.Combine(programs, Path.GetRelativePath(AppContext.BaseDirectory, file));
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.Copy(file, copy, overwrite: true);
            }
            File.WriteAllText(Path.Combine(Folder, MarkerName), "RDPlex live lab");
        }
        var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-Command", StartScript(user, Path.Combine(programs, "RDPlex.Tests.exe")) })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        LiveLabChecks.PumpUntil(() => process.HasExited, TimeSpan.FromSeconds(60));
        Started = LiveLabChecks.PumpUntil(() => Lines().Any(line => line.Contains("started", StringComparison.Ordinal)), TimeSpan.FromSeconds(60));
        LiveLabChecks.Pump(TimeSpan.FromSeconds(3));
        return Started ? "started" : $"didn't start: {(error.IsCompletedSuccessfully ? error.Result.Trim() : "no answer")}";
    }

    /// <param name="little">A small patch instead of a large one, for a picture that changes a little.</param>
    public static void Traffic(bool on, bool little = false)
    {
        if (!Started) return;
        var file = Path.Combine(Folder, TrafficName);
        if (on) File.WriteAllText(file, little ? "" : "much");
        else File.Delete(file);
    }

    /// <summary>How many keys the window had received; pass it to <see cref="KeysSince"/>.</summary>
    public static int KeyCount() => Lines().Length;

    public static string KeysSince(int position) => !Started ? "not measured"
        : Lines().Skip(position).ToArray() is { Length: > 0 } keys ? string.Join("; ", keys) : "none";

    private static string[] Lines()
    {
        try
        {
            using var reader = new StreamReader(new FileStream(Path.Combine(Folder, KeysName), FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete));
            return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }
        catch (IOException)
        {
            return [];
        }
    }

    /// <summary>The window itself (<c>--lab-remote-window</c>), inside the remote session. Refuses without the lab's marker file.</summary>
    public static int Run()
    {
        if (!File.Exists(Path.Combine(Folder, MarkerName))) return 2;
        Application.Run(new Receiver());
        return 0;
    }

    private sealed class Receiver : Form
    {
        private readonly StreamWriter _keys = new(new FileStream(Path.Combine(Folder, KeysName), FileMode.Append, FileAccess.Write,
            FileShare.ReadWrite | FileShare.Delete)) { AutoFlush = true };
        private readonly System.Windows.Forms.Timer _timer = new() { Interval = 100 };
        private readonly Bitmap _noise = new(480, 270, System.Drawing.Imaging.PixelFormat.Format32bppRgb);

        public Receiver()
        {
            Text = "RDPlex live lab";
            WindowState = FormWindowState.Maximized;
            TopMost = true;
            DoubleBuffered = true;
            _timer.Tick += (_, _) => DrawNoise();
            _timer.Start();
            Shown += (_, _) =>
            {
                Activate();
                _keys.WriteLine("started");
            };
        }

        protected override bool ProcessCmdKey(ref Message msg, System.Windows.Forms.Keys keyData)
        {
            _keys.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{keyData}"));
            return true;
        }

        private void DrawNoise()
        {
            var traffic = new FileInfo(Path.Combine(Folder, TrafficName));
            if (!traffic.Exists) return;
            var area = new Rectangle(Point.Empty, traffic.Length > 0 ? _noise.Size : new Size(32, 16));
            var data = _noise.LockBits(area, System.Drawing.Imaging.ImageLockMode.WriteOnly, _noise.PixelFormat);
            var bytes = new byte[data.Stride * data.Height];
            Random.Shared.NextBytes(bytes);
            System.Runtime.InteropServices.Marshal.Copy(bytes, 0, data.Scan0, bytes.Length);
            _noise.UnlockBits(data);
            using var graphics = CreateGraphics();
            graphics.DrawImage(_noise, 40, 40, area, GraphicsUnit.Pixel);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Dispose();
                _noise.Dispose();
                _keys.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
