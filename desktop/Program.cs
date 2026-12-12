using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

internal sealed class Program
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindow(string className, string? title);
    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);

    const string Name = "ChatGPT Quota";
    readonly Window slot = new() {
        Title = Name, Width = 415, Height = 220, WindowStartupLocation = WindowStartupLocation.CenterScreen,
        WindowState = WindowState.Minimized, ShowActivated = false
    };
    readonly Window display = new() {
        Title = "Quota display", WindowStyle = WindowStyle.None, ShowInTaskbar = false,
        ResizeMode = ResizeMode.NoResize, AllowsTransparency = true, ShowActivated = false,
        Background = new SolidColorBrush(Color.FromRgb(10, 48, 92)), Cursor = Cursors.Hand
    };
    readonly TextBlock percent = Line("…"), time = Line("--:--");
    readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
    readonly CancellationTokenSource stop = new();
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    readonly Forms.NotifyIcon alert = new() { Text = Name, Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) };
    readonly DispatcherTimer hideAlert = new() { Interval = TimeSpan.FromSeconds(12) };
    DateTimeOffset exposeUntil, nextRead, lastSuccess;
    Quota? quota;
    bool reading, measuring;
    string? error;
    Rect previous = Rect.Empty;
    IntPtr owner;
    long keepVisibleUntil;
    readonly Desktops desktops = new();

    [STAThread]
    static void Main()
    {
        using var mutex = new Mutex(true, @"Local\ChatGPTQuota.Desktop", out bool first);
        if (!first) return;
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        var program = new Program();
        app.MainWindow = program.slot;
        app.Startup += (_, _) => program.Start();
        app.Run();
    }

    static TextBlock Line(string value) => new() {
        Text = value, FontFamily = new FontFamily("Segoe UI"), FontSize = 13,
        Foreground = Brushes.White, TextAlignment = TextAlignment.Center,
        LineStackingStrategy = LineStackingStrategy.BlockLineHeight, LineHeight = 15
    };

    void Start()
    {
        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(percent);
        panel.Children.Add(time);
        display.Content = panel;
        display.MouseLeftButtonUp += (_, _) => _ = Refresh();
        var menu = new ContextMenu();
        void Item(string title, Action action)
        {
            var item = new MenuItem { Header = title };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Item("Обновить", () => _ = Refresh());
        Item("Показать кнопку Q на 30 секунд", Expose);
        Item("Выход", slot.Close);
        display.ContextMenu = menu;
        var content = new StackPanel { Margin = new Thickness(16) };
        content.Children.Add(status);
        content.Children.Add(new TextBlock {
            Text = "Чтобы закрепить виджет, нажми правой кнопкой на Q и выбери «Закрепить на панели задач». Перетащи Q под «Пуск».",
            TextWrapping = TextWrapping.Wrap
        });
        var button = new Button { Content = "Показать Q на 30 секунд", Margin = new Thickness(0, 12, 0, 0) };
        button.Click += (_, _) => Expose();
        content.Children.Add(button);
        slot.Content = content;
        slot.Closed += (_, _) => { timer.Stop(); desktops.Dispose(); stop.Cancel(); hideAlert.Stop(); alert.Dispose(); };
        hideAlert.Tick += (_, _) => { alert.Visible = false; hideAlert.Stop(); };
        slot.Show();
        desktops.Watch(slot.Dispatcher, () =>
        {
            keepVisibleUntil = Environment.TickCount64 + 900;
            Tick();
        });
        timer.Tick += (_, _) => Tick();
        timer.Start();
        Tick();
    }

    void Expose()
    {
        exposeUntil = DateTimeOffset.Now.AddSeconds(30);
        display.Hide();
        slot.WindowState = WindowState.Minimized;
    }

    async Task Refresh()
    {
        if (reading) return;
        reading = true;
        try
        {
            var data = await Task.Run(() => Quota.ReadAsync(stop.Token));
            if (stop.IsCancellationRequested) return;
            var now = DateTimeOffset.Now;
            bool reset = quota != null && now >= quota.Reset && data.Reset > now;
            quota = data;
            lastSuccess = now;
            error = null;
            if (reset && data.Remaining > 0 && data.Allowed)
            {
                alert.Visible = true;
                alert.ShowBalloonTip(6000, "ChatGPT: лимит обновился",
                    $"Можно продолжать. Осталось {data.Remaining:0}%.", Forms.ToolTipIcon.Info);
                hideAlert.Start();
            }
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

    void Tick()
    {
        desktops.Follow(new WindowInteropHelper(slot).Handle, new WindowInteropHelper(display).Handle);
        var now = DateTimeOffset.Now;
        if (now >= nextRead) _ = Refresh();
        if (quota != null)
        {
            int minutes = Math.Max(0, (int)Math.Ceiling((quota.Reset - now).TotalMinutes));
            percent.Text = $"{quota.Remaining:0}%";
            time.Text = now >= quota.Reset ? "--:--" : $"{minutes / 60}:{minutes % 60:00}";
        }
        string details = quota == null ? "Получение квоты" :
            $"Осталось {percent.Text} · до сброса {time.Text} · данные на {lastSuccess:HH:mm:ss}";
        if (reading) details += " · обновление";
        else if (error != null) details += "\n" + error;
        if (status.Text != details) display.ToolTip = status.Text = details;
        if (!measuring && now >= exposeUntil) _ = Position();
    }

    // Let Explorer reserve space for our regular application button. Only draw over that button.
    static Rect FindSlot(IntPtr bar)
    {
        if (bar == IntPtr.Zero) return Rect.Empty;
        var element = AutomationElement.FromHandle(bar);
        var bounds = element.Current.BoundingRectangle;
        if (bounds.Width >= bounds.Height) return Rect.Empty;
        var buttons = element.FindAll(TreeScope.Descendants, new PropertyCondition(
            AutomationElement.ClassNameProperty, "Taskbar.TaskListButtonAutomationPeer"));
        foreach (AutomationElement button in buttons)
        {
            var info = button.Current;
            if (info.IsOffscreen || !string.Equals(info.AutomationId, "Appid: " + Environment.ProcessPath,
                StringComparison.OrdinalIgnoreCase)) continue;
            var r = info.BoundingRectangle;
            if (bounds.Contains(r) && r.Height >= 30 && r.Width >= 36) return r;
        }
        return Rect.Empty;
    }

    async Task Position()
    {
        measuring = true;
        try
        {
            var bar = FindWindow("Shell_TrayWnd", null);
            var r = await Task.Run(() => FindSlot(bar));
            if (stop.IsCancellationRequested || DateTimeOffset.Now < exposeUntil) return;
            if (r.IsEmpty)
            {
                if (bar != owner || Environment.TickCount64 >= keepVisibleUntil) display.Hide();
                return;
            }
            var helper = new WindowInteropHelper(display);
            if (owner != bar) { helper.Owner = bar; owner = bar; }
            if (r == previous && display.IsVisible) return;
            if (!display.IsVisible) display.Show();
            if (SetWindowPos(helper.Handle, -1, (int)r.X, (int)r.Y, (int)r.Width, (int)r.Height, 0x10))
                previous = r;
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException)
        {
            if (!stop.IsCancellationRequested && Environment.TickCount64 >= keepVisibleUntil) display.Hide();
        }
        finally { measuring = false; }
    }
}
