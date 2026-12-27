using System.Runtime.InteropServices;
using System.Windows;
using App.Core;
using Velopack;

namespace App.Host.Windows;

public partial class Program : Application
{
    private const int AnyProcess = -1;
    private EventWaitHandle? _show;

    [STAThread]
    private static void Main()
    {
        // Behandelt Installation und Updates; kann den Prozess dabei beenden.
        VelopackApp.Build().Run();
        var app = new Program();
        app.InitializeComponent();
        app.Run();
    }

    private void OnStartup(object sender, StartupEventArgs e)
    {
        var folder = Platform.DataFolder(e.Args);

        // Zwei Instanzen auf derselben Datenbank würden sich doppelt anmelden.
        var profile = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(folder.ToLowerInvariant())))[..16];
        // Ein weiterer Start holt darum nur das laufende Fenster nach vorn.
        _show = new EventWaitHandle(false, EventResetMode.AutoReset, "Beisl-" + profile, out var first);
        if (!first)
        {
            AllowSetForegroundWindow(AnyProcess);
            _show.Set();
            Shutdown();
            return;
        }
        var window = new MainWindow(folder, profile);
        window.Show();
        ThreadPool.RegisterWaitForSingleObject(_show, (_, _) => Dispatcher.BeginInvoke(window.Reopen), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    [DllImport("user32")]
    private static extern bool AllowSetForegroundWindow(int process);
}
