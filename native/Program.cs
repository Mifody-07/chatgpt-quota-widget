using System;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class Program : ApplicationContext
{
    // The widget has no owner window. Mark its popup as a tool window before
    // it is shown so Explorer never creates a taskbar button for the menu.
    sealed class PanelMenu : ContextMenuStrip
    {
        const int WsExToolWindow = 0x80;
        const int WsExAppWindow = 0x40000;

        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                parameters.ExStyle = (parameters.ExStyle & ~WsExAppWindow) | WsExToolWindow;
                return parameters;
            }
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindow(string name, string? title);
    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
    [DllImport("Windows.UI.Xaml.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern int InitializeXamlDiagnosticsEx(string endpoint, int pid, string framework,
        string extension, Guid panelId, string data);

    const string SharedName = @"Local\QuotaPanel.v4";
    readonly MemoryMappedFile channel = MemoryMappedFile.CreateNew(SharedName, 65536);
    readonly MemoryMappedViewAccessor state;
    readonly System.Windows.Forms.Timer timer = new() { Interval = 250 };
    readonly CancellationTokenSource stop = new();
    readonly PanelMenu menu = new();
    readonly NotifyIcon notice = new() { Icon = System.Drawing.SystemIcons.Information, Text = "ChatGPT Quota" };
    readonly ToolStripLabel status = new("Загрузка...");
    DateTimeOffset nextRead, hideNotice, updated;
    Quota? quota;
    bool reading;
    int clicks, menus, attachedPid;
    long lastAttempt;
    string? error;
    static string LogPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ChatGPTQuota", "panel.log");

    static void Log(string text)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            File.AppendAllText(LogPath, $"{DateTime.Now:HH:mm:ss} {text}\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    [STAThread]
    static void Main(string[] args)
    {
        using var mutex = new Mutex(true, @"Local\QuotaPanel.Host", out bool first);
        if (!first)
        {
            using var file = MemoryMappedFile.OpenExisting(SharedName);
            using var view = file.CreateViewAccessor();
            if (args is ["--exit"]) view.Write(56, -1);
            else if (args is ["--layout", var mode] && int.TryParse(mode, out var n) && n is >= 0 and <= 2)
                view.Write(4, n);
            else view.Write(24, view.ReadInt32(24) + 1);
            return;
        }
        if (args is ["--exit"]) return;
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        using var app = new Program(args is ["--probe"]);
        Application.Run(app);
    }

    Program(bool probe)
    {
        state = channel.CreateViewAccessor();
        state.Write(4, probe ? 0 : 1);
        state.Write(8, 1);
        state.Write(12, -1);
        state.Write(16, -1);
        menu.Items.Add(status);
        menu.Items.Add("Обновить", null, (_, _) => _ = Refresh());
        menu.Items.Add("Выход", null, (_, _) => ExitThread());
        timer.Tick += (_, _) => Tick();
        timer.Start();
        Log("start");
    }

    static void Connect(int pid)
    {
        string library = Path.Combine(AppContext.BaseDirectory, "QuotaPanel.Xaml4.dll");
        var cls = new Guid("78093927-36c6-43e7-bc91-adf9c17143cb");
        int result = 0;
        for (int i = 1; i <= 16; i++)
        {
            result = InitializeXamlDiagnosticsEx($"VisualDiagConnection{i}", pid, "", library, cls, "");
            if (result != unchecked((int)0x80070490)) break;
        }
        Log($"taskbar diagnostics: 0x{result:X8}");
    }

    void Tick()
    {
        if (state.ReadInt32(56) == -1) { ExitThread(); return; }
        var now = DateTimeOffset.Now;
        state.Write(0, Environment.TickCount);
        if (now >= nextRead && !reading) _ = Refresh();
        if (notice.Visible && now >= hideNotice) notice.Visible = false;
        int minutes = quota == null || quota.Reset <= now ? -1 :
            (int)Math.Ceiling((quota.Reset - now).TotalMinutes);
        state.Write(16, minutes);
        if (clicks != state.ReadInt32(20)) { clicks = state.ReadInt32(20); _ = Refresh(); }
        if (menus != state.ReadInt32(24))
        {
            menus = state.ReadInt32(24);
            status.Text = error ?? (quota == null ? "Получение данных" :
                $"Осталось {quota.Remaining:0}% · обновлено в {updated:HH:mm:ss}");
            menu.Show(Cursor.Position);
        }
        if (lastAttempt == 0) { lastAttempt = Environment.TickCount64; return; }
        if (Environment.TickCount64 - lastAttempt < 1500) return;
        lastAttempt = Environment.TickCount64;
        var bar = FindWindow("Shell_TrayWnd", null);
        if (bar == IntPtr.Zero || GetWindowThreadProcessId(bar, out int pid) == 0 || pid == attachedPid) return;
        using var shell = Process.GetProcessById(pid);
        if (!string.Equals(shell.MainModule?.FileName, Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.Windows), "explorer.exe"), StringComparison.OrdinalIgnoreCase)) return;
        bool restarted = attachedPid != 0;
        attachedPid = pid;
        if (restarted || state.ReadInt32(28) == 0)
            _ = Task.Run(() => Connect(pid));
    }

    async Task Refresh()
    {
        if (reading) return;
        reading = true;
        try
        {
            var data = await Task.Run(() => Quota.ReadAsync(stop.Token));
            if (stop.IsCancellationRequested) return;
            updated = DateTimeOffset.Now;
            if (quota != null && updated >= quota.Reset && data.Reset > updated && data.Remaining > 0 && data.Allowed)
            {
                hideNotice = updated.AddSeconds(12);
                notice.Visible = true;
                notice.ShowBalloonTip(6000, "ChatGPT: лимит обновился",
                    $"Осталось {data.Remaining:0}%.", ToolTipIcon.Info);
            }
            quota = data;
            error = null;
            state.Write(12, (int)Math.Round(data.Remaining));
        }
        catch (Exception ex) { error = ex.Message; }
        finally
        {
            var now = DateTimeOffset.Now;
            nextRead = now.AddMinutes(2);
            if (quota != null && quota.Reset > now && quota.Reset < nextRead) nextRead = quota.Reset;
            reading = false;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            timer.Dispose();
            stop.Cancel();
            notice.Dispose();
            menu.Dispose();
            state.Write(0, Environment.TickCount - 30000);
            state.Dispose();
            channel.Dispose();
        }
        base.Dispose(disposing);
    }
}
