using App.Core;
using App.Host.Linux;
using App.UI;
using Irc.Storage;
using Microsoft.Extensions.DependencyInjection;
using Photino.Blazor;
using Photino.NET;
using Velopack;

// Behandelt Updates; kann den Prozess dabei beenden.
VelopackApp.Build().Run();

var folder = Platform.DataFolder(args);
FileStream single;
// Zwei Instanzen auf derselben Datenbank würden sich doppelt anmelden.
try { single = new(Path.Combine(folder, "lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
catch (IOException)
{
    Console.Error.WriteLine("Beisl läuft mit diesem Profil bereits.");
    return 1;
}

using (single)
using (var database = new ChatDatabase(Path.Combine(folder, "chat.db")))
{
    var chat = new ChatService(database, new LibsecretStore(folder));
    var builder = PhotinoBlazorAppBuilder.CreateDefault(args);
    builder.RootComponents.Add<Shell>("#app");
    builder.Services.AddSingleton(chat).AddSingleton<LinkPreviews>().AddSingleton<FileUploads>().AddSingleton<Updater>()
        .AddSingleton<IDesktop>(services => new LinuxDesktop(services.GetRequiredService<PhotinoWindow>(), chat));

    var app = builder.Build();
    app.Services.GetRequiredService<IDesktop>(); // Ereignisse anmelden, bevor das Fenster entsteht
    app.MainWindow.SetLogVerbosity(0).SetTitle(LinuxDesktop.Title).SetIconFile(Path.Combine(AppContext.BaseDirectory, "icon.png"))
        .SetSize(1200, 800).SetMinSize(640, 400).Center()
#if !DEBUG
        .SetDevToolsEnabled(false).SetContextMenuEnabled(false)
#endif
        ;
    app.Run();
}
return 0;
