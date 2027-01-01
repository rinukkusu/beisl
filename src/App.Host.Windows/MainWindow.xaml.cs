using System.ComponentModel;
using System.IO;
using System.Windows;
using App.Core;
using Irc.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace App.Host.Windows;

public partial class MainWindow : Window
{
    private readonly ChatDatabase _database;
    private readonly ChatService _chat;
    private readonly WindowsDesktop _desktop;
    private bool _quitting;

    public MainWindow(string folder, string profile)
    {
        _database = new(Path.Combine(folder, "chat.db"));
        _chat = new(_database, new WindowsSecretStore($"Beisl/{profile}/"));
        InitializeComponent();
        _desktop = new(this, Quit);
        _chat.NotificationRequested += _desktop.Notify;

        var services = new ServiceCollection();
        services.AddWpfBlazorWebView();
#if DEBUG
        services.AddBlazorWebViewDeveloperTools();
#endif
        services.AddSingleton(_chat);
        services.AddSingleton<LinkPreviews>();
        services.AddSingleton<FileUploads>();
        services.AddSingleton<Updater>();
        services.AddSingleton<IDesktop>(_desktop);
        WebView.Services = services.BuildServiceProvider();
        WebView.BlazorWebViewInitializing += (_, e) => e.UserDataFolder = Path.Combine(folder, "WebView");
        WebView.BlazorWebViewInitialized += (_, e) => e.WebView.DefaultBackgroundColor = System.Drawing.Color.FromArgb(0x16, 0x18, 0x1D);
    }

    /// <summary>Holt das Fenster zurück, auch aus dem Infobereich.</summary>
    public void Reopen() => _desktop.Show();

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_quitting) return;
        e.Cancel = true;
        if (!_chat.Settings.KeepRunning)
        {
            Quit();
            return;
        }
        Hide();
        if (_chat.Settings.KeepRunningExplained) return;
        _desktop.ExplainTray();
        _chat.UpdateSettings(_chat.Settings with { KeepRunningExplained = true });
    }

    // Erst abmelden, dann schließen; das Fenster verschwindet sofort.
    private async void Quit()
    {
        if (_quitting) return;
        _quitting = true;
        Hide();
        _desktop.Dispose();
        await Task.WhenAny(Task.Run(async () => await _chat.DisposeAsync()), Task.Delay(3000));
        _database.Dispose();
        Application.Current.Shutdown();
    }
}
