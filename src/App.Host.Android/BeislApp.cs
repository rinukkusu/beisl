using Microsoft.AspNetCore.Components.WebView.Maui;

namespace App.Host.Mobile;

public sealed class BeislApp(AndroidDevice device) : Application
{
    protected override Window CreateWindow(IActivationState? activationState) => new(new MainPage(device)) { Title = "Beisl" };
}

public sealed class MainPage : ContentPage
{
    private readonly AndroidDevice _device;

    public MainPage(AndroidDevice device)
    {
        _device = device;
        SafeAreaEdges = SafeAreaEdges.None; // macht MainActivity, samt Tastatur
        var view = new BlazorWebView { HostPage = "wwwroot/index.html", BackgroundColor = Colors.Transparent };
        view.RootComponents.Add(new RootComponent { Selector = "#app", ComponentType = typeof(App.UI.Shell) });
        Content = view;
    }

    protected override bool OnBackButtonPressed()
    {
        _device.OnBack();
        return true;
    }
}
