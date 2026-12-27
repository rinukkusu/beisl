using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using App.Core;
using Forms = System.Windows.Forms;

namespace App.Host.Windows;

/// <summary>Infobereich, Benachrichtigungen, Titelleiste und Blinken in der Taskleiste.</summary>
public sealed class WindowsDesktop : IDesktop, IDisposable
{
    private const int UseImmersiveDarkMode = 20;
    private const uint FlashTray = 2, FlashUntilForeground = 12;

    private readonly Window _window;
    private readonly Forms.NotifyIcon _tray;
    private readonly string _title;
    private readonly Action _quit;
    private long _notifiedBuffer;

    public WindowsDesktop(Window window, Action quit)
    {
        (_window, _title, _quit) = (window, window.Title, quit);
        using var icon = Application.GetResourceStream(new Uri("pack://application:,,,/app.ico")).Stream;
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Öffnen", null, (_, _) => Show());
        menu.Items.Add("Beenden", null, (_, _) => quit());
        _tray = new() { Icon = new System.Drawing.Icon(icon), Text = _title, Visible = true, ContextMenuStrip = menu };
        _tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) Show(); };
        _tray.BalloonTipClicked += (_, _) => 
        {
            Show();
            if (_notifiedBuffer != 0) NotificationClicked?.Invoke(_notifiedBuffer);
        };
        window.Activated += (_, _) => SetActive(true);
        window.Deactivated += (_, _) => SetActive(false);
        IsWindowActive = window.IsActive;
    }

    public bool HasTray => true;
    public bool IsWindowActive { get; private set; }
    public event Action? WindowActiveChanged;
    public event Action<long>? NotificationClicked;

    public void Show()
    {
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    public void Notify(ChatNotification notification) => _window.Dispatcher.BeginInvoke(() =>
    {
        _notifiedBuffer = notification.BufferId;
        var text = notification.Text.Length > 200 ? notification.Text[..200] + "…" : notification.Text;
        _tray.ShowBalloonTip(5000, Limit(notification.Title, 63), text.Length == 0 ? " " : text, Forms.ToolTipIcon.None);
        var flash = new FlashInfo { Size = Marshal.SizeOf<FlashInfo>(), Window = Handle, Flags = FlashTray | FlashUntilForeground, Count = 3 };
        FlashWindowEx(ref flash);
    });

    /// <summary>Sagt einmal, wohin das Fenster verschwunden ist.</summary>
    public void ExplainTray()
    {
        _notifiedBuffer = 0;
        _tray.ShowBalloonTip(8000, "Beisl läuft hier weiter", "Klick auf das Symbol öffnet es wieder, Rechtsklick beendet es. Ändern kannst du das in den Einstellungen.", Forms.ToolTipIcon.None);
    }

    public void Quit() => _window.Dispatcher.BeginInvoke(_quit);

    public void SetBadge(int count) => _window.Dispatcher.BeginInvoke(() =>
    {
        _window.Title = count > 0 ? $"({count}) {_title}" : _title;
        _tray.Text = count > 0 ? $"{_title}: {count} neu" : _title;
    });

    public void SetTitleBar(bool dark, string background) => _window.Dispatcher.BeginInvoke(() =>
    {
        var on = dark ? 1 : 0;
        _ = DwmSetWindowAttribute(Handle, UseImmersiveDarkMode, ref on, sizeof(int));
    });

    public void Dispose()
    {
        _tray.Visible = false;
        _tray.Dispose();
    }

    private IntPtr Handle => new WindowInteropHelper(_window).Handle;
    private static string Limit(string text, int length) => text.Length > length ? text[..(length - 1)] + "…" : text;

    private void SetActive(bool active)
    {
        IsWindowActive = active;
        WindowActiveChanged?.Invoke();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public int Size;
        public IntPtr Window;
        public uint Flags, Count, Timeout;
    }

    [DllImport("user32")]
    private static extern bool FlashWindowEx(ref FlashInfo info);
    [DllImport("dwmapi")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
