using App.Core;
using Irc.Storage;

namespace App.Host.Mobile;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<BeislApp>();
        builder.Services.AddMauiBlazorWebView();
#if DEBUG
        builder.Services.AddBlazorWebViewDeveloperTools();
#endif
        // Alles gehört der App und nicht dem Fenster: Der Dienst braucht es auch ohne.
        builder.Services
            .AddSingleton(_ => new ChatDatabase(Path.Combine(FileSystem.AppDataDirectory, "chat.db")))
            .AddSingleton<ISecretStore, KeystoreSecretStore>()
            .AddSingleton(services => new ChatService(services.GetRequiredService<ChatDatabase>(), services.GetRequiredService<ISecretStore>(), new() { FontSize = 16 }))
            .AddSingleton<LinkPreviews>()
            .AddSingleton<FileUploads>()
            .AddSingleton(_ => new Updater(ApkUpdates.Create()))
            .AddSingleton<AndroidDevice>()
            .AddSingleton<IDesktop>(services => services.GetRequiredService<AndroidDevice>());
        return builder.Build();
    }
}
