using System;
using System.Diagnostics;
using System.Drawing;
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
        const int WmActivateApp = 0x1c, WmCancelMode = 0x1f;
        readonly System.Windows.Forms.Timer inactive = new() { Interval = 25 };
        IntPtr foreground;
        MouseButtons previousButtons;

        [DllImport("user32.dll")]
        static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        static extern short GetAsyncKeyState(int key);

        public PanelMenu()
        {
            inactive.Tick += (_, _) =>
            {
                var current = GetForegroundWindow();
                if (current == Handle) { inactive.Stop(); return; }
                var pressed = MouseButtons & ~previousButtons;
                previousButtons = MouseButtons;
                if (GetAsyncKeyState((int)Keys.Escape) < 0)
                    Close(ToolStripDropDownCloseReason.Keyboard);
                else if (pressed != MouseButtons.None && !Bounds.Contains(Cursor.Position))
                    Close(ToolStripDropDownCloseReason.AppClicked);
                else if (current != foreground)
                    Close(ToolStripDropDownCloseReason.AppFocusChange);
            };
            Closed += (_, _) => inactive.Stop();
        }

        public void Open(Point anchor)
        {
            Show(anchor, ToolStripDropDownDirection.BelowRight);
            // A standalone drop-down has no active parent form to receive
            // keyboard input or activation changes from other applications.
            SetForegroundWindow(Handle);
            // Explorer can keep focus. Raise only the popup, independently of activation.
            const uint NoSize = 1, NoMove = 2, NoActivate = 0x10, NoOwnerZOrder = 0x200;
            if (Visible && !SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0,
                    NoSize | NoMove | NoActivate | NoOwnerZOrder))
                Log($"SetWindowPos: {Marshal.GetLastWin32Error()}");
            foreground = GetForegroundWindow();
            // Explorer may retain foreground ownership after a taskbar click.
            // In that case WinForms gets neither Esc nor the outside mouse-down.
            if (Visible && foreground != Handle)
            {
                previousButtons = MouseButtons;
                inactive.Start();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) inactive.Dispose();
            base.Dispose(disposing);
        }

        protected override void WndProc(ref Message m)
        {
            if (Visible && (m.Msg == WmCancelMode || (m.Msg == WmActivateApp && m.WParam == IntPtr.Zero)))
                Close(ToolStripDropDownCloseReason.AppFocusChange);
            base.WndProc(ref m);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData != Keys.Escape) return base.ProcessCmdKey(ref msg, keyData);
            Close(ToolStripDropDownCloseReason.Keyboard);
            return true;
        }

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
    static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
    [StructLayout(LayoutKind.Sequential)]
    struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
    [DllImport("Windows.UI.Xaml.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern int InitializeXamlDiagnosticsEx(string endpoint, int pid, string framework,
        string extension, Guid panelId, string data);

    const string SharedName = @"Local\QuotaPanel.v8";
    const string InputName = SharedName + ".input";
    readonly EventWaitHandle input = new(false, EventResetMode.AutoReset, InputName);
    readonly RegisteredWaitHandle inputWait;
    bool stopping;
    long dismissedAt;
    Rectangle widget;
    readonly MemoryMappedFile channel = MemoryMappedFile.CreateNew(SharedName, 65536);
    readonly MemoryMappedViewAccessor state;
    readonly System.Windows.Forms.Timer timer = new() { Interval = 250 };
    CodexSession? session;
    readonly PanelMenu menu = new();
    readonly NotifyIcon notice = new() { Icon = System.Drawing.SystemIcons.Information, Text = "ChatGPT Quota" };
    readonly ToolStripLabel status = new("Загрузка...");
    DateTimeOffset nextRead, hideNotice, updated, lastAttemptAt;
    readonly ToolStripMenuItem intervalItem = new();
    readonly ToolStripMenuItem notifyItem = new("Уведомлять о сбросе лимита") { CheckOnClick = true };
    readonly ToolStripMenuItem startupItem = new("Запускать вместе с Windows");
    readonly StartupShortcut startup = new(Environment.GetFolderPath(Environment.SpecialFolder.Startup),
        Environment.ProcessPath!);
    Settings settings = Settings.Load();
    IntervalDialog? dialog;
    int failures;
    Quota? quota;
    bool reading;
    int clicks, menus, attachedPid;
    long lastAttempt;
    string? error;
    static string LogPath => Path.Combine(Settings.Folder, "panel.log");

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
            else
            {
                view.Write(24, view.ReadInt32(24) + 1);
                using var signal = EventWaitHandle.OpenExisting(InputName);
                signal.Set();
            }
            return;
        }
        if (args is ["--exit"]) return;
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        if (!File.Exists(ExtensionPath))
        {
            MessageBox.Show("Не найден файл QuotaPanel.Xaml8.dll.\nЗапусти QuotaPanel.exe из папки с полной сборкой.",
                "ChatGPT Quota", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        using var app = new Program(args is ["--probe"]);
        Application.Run(app);
    }

    Program(bool probe)
    {
        state = channel.CreateViewAccessor();
        state.Write(4, probe ? 0 : 1);
        state.Write(8, 1);
        state.Write(64, settings.ShowWeekly ? 1 : 0);
        PublishWindows(DateTimeOffset.Now);
        menu.Items.Add(status);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Обновить сейчас", null, (_, _) => Refresh());
        // Finish the menu command before entering the dialog's modal message loop.
        intervalItem.Click += (_, _) => menu.BeginInvoke(ChangeInterval);
        menu.Items.Add(intervalItem);
        notifyItem.Checked = settings.NotifyOnReset;
        notifyItem.Click += (_, _) => SaveSettings(settings with { NotifyOnReset = notifyItem.Checked });
        menu.Items.Add(notifyItem);
        startupItem.Click += (_, _) => CheckStartup(toggle: true);
        menu.Items.Add(startupItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Выход", null, (_, _) => ExitThread());
        menu.Closed += (_, e) =>
        {
            // RightTapped arrives on release, after Explorer may have already
            // dismissed the menu on the corresponding button-down.
            if (e.CloseReason is ToolStripDropDownCloseReason.AppFocusChange or ToolStripDropDownCloseReason.AppClicked
                && widget.Contains(Cursor.Position) && Control.MouseButtons.HasFlag(MouseButtons.Right))
                dismissedAt = Environment.TickCount64;
        };
        _ = menu.Handle;
        var ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        inputWait = ThreadPool.RegisterWaitForSingleObject(input,
            (_, _) => ui.Post(_ => HandleInput(), null), null, Timeout.Infinite, false);
        timer.Tick += (_, _) => Tick();
        timer.Start();
        Log("start");
    }

    void CheckStartup(bool toggle)
    {
        try
        {
            if (toggle) startup.SetEnabled(!startupItem.Checked);
            startupItem.Checked = startup.Enabled;
            startupItem.Enabled = true;
            startupItem.ToolTipText = "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException)
        {
            startupItem.Enabled = false;
            startupItem.ToolTipText = ex.Message;
            Log("Автозапуск: " + ex.Message);
            if (toggle) MessageBox.Show(ex.Message, "Автозапуск", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    void ChangeInterval()
    {
        using var editor = new IntervalDialog(settings.IntervalSeconds);
        dialog = editor;
        try
        {
            if (editor.ShowDialog() != DialogResult.OK) return;
            SaveSettings(settings with { IntervalSeconds = editor.Seconds });
        }
        finally { dialog = null; }
    }

    void SaveSettings(Settings next)
    {
        try
        {
            next.Save();
            bool reschedule = next.IntervalSeconds != settings.IntervalSeconds;
            settings = next;
            if (!settings.NotifyOnReset) notice.Visible = false;
            if (reschedule) Schedule();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            notifyItem.Checked = settings.NotifyOnReset;
            MessageBox.Show("Не удалось сохранить настройки.\n" + ex.Message, "ChatGPT Quota",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    static string ExtensionPath => Path.Combine(AppContext.BaseDirectory, "QuotaPanel.Xaml8.dll");

    static void Connect(int pid)
    {
        var cls = new Guid("98ed2ea7-598b-4d2c-b3f4-27a7376a4190");
        int result = 0;
        for (int i = 1; i <= 16; i++)
        {
            result = InitializeXamlDiagnosticsEx($"VisualDiagConnection{i}", pid, "", ExtensionPath, cls, "");
            if (result != unchecked((int)0x80070490)) break;
        }
        Log($"taskbar diagnostics: 0x{result:X8}");
    }

    void PublishWindows(DateTimeOffset now)
    {
        void WriteWindow(int offset, double? remaining, DateTimeOffset? reset)
        {
            state.Write(offset, remaining is double value ? (int)Math.Round(value) : -1);
            state.Write(offset + 4, reset is DateTimeOffset at && at > now
                ? (int)Math.Ceiling((at - now).TotalMinutes) : -1);
        }
        WriteWindow(12, quota?.Remaining, quota?.Reset);
        WriteWindow(68, quota?.Weekly?.Remaining, quota?.Weekly?.Reset);
    }

    void Tick()
    {
        if (state.ReadInt32(56) == -1) { ExitThread(); return; }
        var now = DateTimeOffset.Now;
        state.Write(0, Environment.TickCount);
        ReadUpdates();
        if (now >= nextRead) Refresh();
        if (notice.Visible && now >= hideNotice) notice.Visible = false;
        PublishWindows(now);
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

    Rectangle WidgetBounds()
    {
        var bar = FindWindow("Shell_TrayWnd", null);
        if (bar == IntPtr.Zero || !GetWindowRect(bar, out var r) || r.Bottom <= r.Top ||
            r.Right - r.Left >= r.Bottom - r.Top) return Rectangle.Empty;
        // The taskbar reports the Start position and grid height in XAML units.
        int gridHeight = state.ReadInt32(48);
        int startBottom = state.ReadInt32(36) + state.ReadInt32(40);
        if (gridHeight <= 0 || startBottom <= 0) return Rectangle.Empty;
        double scale = (double)(r.Bottom - r.Top) / gridHeight;
        return new Rectangle(r.Left, r.Top + (int)Math.Round(startBottom * scale),
            r.Right - r.Left, (int)Math.Round(32 * scale));
    }

    void HandleInput()
    {
        if (stopping) return;
        int left = state.ReadInt32(20), right = state.ReadInt32(24);
        if (left != clicks)
        {
            clicks = left;
            menu.Close();
            // Match Explorer even when several clicks share one input signal.
            bool weekly = ((state.ReadInt32(64) ^ left) & 1) != 0;
            if (weekly != settings.ShowWeekly)
            {
                settings = settings with { ShowWeekly = weekly };
                SaveSettings(settings);
            }
        }
        if (right == menus) return;
        var count = unchecked(right - menus);
        menus = right;
        if ((count & 1) == 0) return;
        if (dialog != null) { dialog.Activate(); return; }
        if (menu.Visible) { menu.Close(); return; }
        if (dismissedAt != 0 && Environment.TickCount64 - dismissedAt < SystemInformation.DoubleClickTime)
        {
            dismissedAt = 0;
            return;
        }
        CheckStartup(toggle: false);
        intervalItem.Text = $"Изменить интервал опроса ({settings.IntervalSeconds} с)…";
        var remaining = settings.ShowWeekly ? quota?.Weekly?.Remaining : quota?.Remaining;
        var period = settings.ShowWeekly ? "Неделя" : "5 часов";
        status.Text = error ?? (remaining is double value
            ? $"{period}: осталось {value:0}% · обновлено в {updated:HH:mm:ss}"
            : quota == null ? "Получение данных" : "Нет данных о недельном лимите");
        widget = WidgetBounds();
        // A second launch can request the menu before the widget has loaded.
        var point = widget.IsEmpty ? Cursor.Position : new Point(widget.Right + 4, widget.Top);
        menu.Open(point);
    }

    void Refresh()
    {
        if (reading) return;
        session ??= new CodexSession();
        reading = true;
        session.Request();
    }

    void Schedule()
    {
        int intervalSeconds = settings.IntervalSeconds;
        var delay = failures == 0 ? intervalSeconds :
            Math.Min(3600, intervalSeconds * (1 << Math.Min(failures, 7)));

        nextRead = lastAttemptAt.AddSeconds(delay);

        if (quota != null && quota.Reset > lastAttemptAt && quota.Reset < nextRead)
            nextRead = quota.Reset;

        if (quota?.Weekly is { Reset: var weeklyReset } &&
            weeklyReset > lastAttemptAt && weeklyReset < nextRead)
            nextRead = weeklyReset;
    }

    void ReadUpdates()
    {
        if (session == null) return;
        bool finished = session.Finished;
        while (session.TryRead(out var update) && update != null)
        {
            if (update.IsReply)
            {
                reading = false;
                lastAttemptAt = DateTimeOffset.Now;
            }
            if (update.Data is not Quota data)
            {
                error = update.Error;
                failures++;
                Schedule();
                continue;
            }
            updated = DateTimeOffset.Now;
            if (settings.NotifyOnReset && quota != null && updated >= quota.Reset &&
                data.Reset > updated && data.Remaining > 0 && data.Allowed)
            {
                hideNotice = updated.AddSeconds(12);
                notice.Visible = true;
                notice.ShowBalloonTip(6000, "ChatGPT: лимит обновился",
                    $"Осталось {data.Remaining:0}%.", ToolTipIcon.Info);
            }
            quota = data;
            error = null;
            failures = 0;
            Schedule();
        }
        if (finished)
        {
            session.Dispose();
            session = null;
            reading = false;
            // Recover quickly from a broken pipe, but back off on repeated failures.
            nextRead = DateTimeOffset.Now.AddSeconds(Math.Min(300, 5 << Math.Clamp(failures - 1, 0, 6)));
        }
    }

    protected override void Dispose(bool disposing)
    {
        // WinForms can dispose the context before Main leaves its using scope.
        if (disposing && !stopping)
        {
            stopping = true;
            inputWait.Unregister(null);
            input.Dispose();
            timer.Dispose();
            session?.Dispose();
            notice.Dispose();
            menu.Dispose();
            state.Write(0, Environment.TickCount - 30000);
            state.Dispose();
            channel.Dispose();
        }
        base.Dispose(disposing);
    }
}
