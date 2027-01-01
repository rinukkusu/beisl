# Beisl

A desktop IRC client in the spirit of Konversation, just a bit less dated. Built with .NET 10 and Blazor Hybrid, runs on Windows, Linux and Android. A "Beisl" is the Austrian kind of pub where you meet for a chat.

The UI is German only for now.

## Download

Grab the latest version from the [releases](https://github.com/rinukkusu/beisl/releases/latest):

- Windows: `BeislApp-win-Setup.exe`
- Linux: `BeislApp.AppImage`, make it executable and run it. Needs `libwebkit2gtk-4.1`, `libnotify`, `libsecret` and FUSE.
- Android: `Beisl-android.apk`, needs Android 8 or newer on a 64 bit ARM device. You have to allow installing apps from your browser or file manager.

The Windows packages are not signed, so Windows SmartScreen may complain about the installer. Updates are downloaded in the background and applied on the next restart - you can turn that off in the settings. On Android Beisl tells you about a new version and installs it once you tap on it. With mobile data it asks before downloading.

## Features

- TLS (self-signed certificates after checking the fingerprint), SASL PLAIN and SCRAM-SHA-256, automatic reconnect
- Channel tree or tabs, nick list, highlights (words or `/regex/`), notifications. On Windows closing the window keeps Beisl running in the tray, you can turn that off in the settings.
- History in SQLite with full text search (`meeting von:anna`), missed messages via `chathistory`
- soju: networks, history and read state come from the bouncer
- ZNC: works too, use `user/network` as the account and add each network on its own. With more than one device set `AutoClearChanBuffer` and `AutoClearQueryBuffer` to `false`, otherwise ZNC only keeps messages while nobody is connected - Beisl skips what it already knows.
- Info cards for people and channels, with what the server, NickServ and ChanServ know (right click or tap on a nick, click on the channel title)
- Channel list of a server with filter and sorting, also fine with thousands of channels
- Send files and pictures: attach, paste or drop them, Beisl uploads them to [ohw.tf](https://ohw.tf) and puts the link into your message. Anyone with the link can open the file, so pasting and dropping asks first. A small x next to your link deletes the file again, and the settings have a list of everything you uploaded. ohw.tf keeps that list under a key that Beisl makes up, something like `flinker-blauer-dachs-4821` - enter it on your other devices to see the same list there. You can turn uploads off in the settings.
- Replies and reactions, if the server supports them
- Link previews on click, or automatically (off by default, since the linked servers get to see your IP)
- Themes: system, light, dark, midnight, Breeze, Nord, Solarized Light
- On Android the connection stays open in the background, which Android shows as a permanent notification

Left out on purpose: DCC, scripting, plugins.

| Shortcut | Action |
| --- | --- |
| Ctrl+K | Switch channel |
| Ctrl+F, Ctrl+Shift+F | Search here, search everywhere |
| Alt+↑/↓, Alt+1-9 | Next/previous channel, channel by number |
| Alt+Shift+↓ | Next unread channel |
| PgUp/PgDn, Ctrl+Home/End | Move through the history |
| Ctrl+, | Settings |

## Where things are stored

| | Windows | Linux | Android |
| --- | --- | --- | --- |
| Data | `%LOCALAPPDATA%\Beisl` | `~/.local/share/Beisl` | app data, excluded from backups |
| Passwords | Credential Manager | Keyring via libsecret | encrypted with a key from the Android Keystore |

On the desktop, start it with `--data <folder>` to get an independent profile.

## Development

```powershell
dotnet run --project src/App.Host.Windows
dotnet test
```

Use `src/App.Host.Linux` on Linux. `Irc.IntegrationTests` needs Docker and starts its own Ergo and soju containers.

- `src/Irc.Protocol`: parsing and formatting messages, SASL, server features
- `src/Irc.Client`: connection to one server, channels, history
- `src/Irc.Storage`: SQLite database
- `src/App.Core`: networks, buffers, highlights, commands, link previews, file uploads (`IFileHost`, one class per provider), updates - no UI
- `src/App.UI`: Razor components, CSS and JavaScript, platform independent
- `src/App.Host.Windows`: thin WPF host with `BlazorWebView`
- `src/App.Host.Linux`: thin host with Photino (WebKitGTK)
- `src/App.Host.Android`: MAUI host with `BlazorWebView`, foreground service and notifications

The Android project is not part of the normal solution build. It needs `dotnet workload install maui-android`, a JDK 21 and the Android SDK (platform 36, build tools 36). If they aren't found, set `AndroidSdkDirectory` and `JavaSdkDirectory` in `App.Host.Android.csproj.user`:

```powershell
dotnet build src/App.Host.Android -t:Run
```

The UI can be driven via CDP on Windows: set `WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS=--remote-debugging-port=9333` before starting it.

### How the chat view works

- The DOM never holds more than 450 messages (`ChatWindow`). Scrolling loads 150 at a time and drops them at the other end.
- Blazor changes the rows, then a `MutationObserver` fixes the scroll position before the next frame.
- No rows are removed while text is selected (up to about 5,000), otherwise the selection would be lost.
- Copying several messages gives you the log format `[12:34] <nick> text`.
- Link previews are loaded in .NET. Addresses in the local network are blocked, even after redirects.

### Releasing

```powershell
./release.ps1 -Version 0.2.0 -UpdateUrl https://github.com/rinukkusu/beisl -Publish
```

Builds all packages on Windows and uploads them as a GitHub release, using the login from `gh`. Without `-Publish` everything just ends up in `releases/`. Keep the old files in there, they are needed for small delta updates.

The APK is signed with `~/Android/beisl-release.keystore`, which the script creates on first use. Back it up together with the `.password` file next to it - without them Android won't accept any further updates.

The package id in `release.ps1` must never be `Beisl` - Velopack would delete the chat history when uninstalling.

## License

[MIT](LICENSE)
