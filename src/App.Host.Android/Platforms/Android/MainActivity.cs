using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Runtime;
using AndroidX.Core.View;
using Insets = AndroidX.Core.View.WindowInsetsCompat;
using View = Android.Views.View;

namespace App.Host.Mobile;

[Application]
public sealed class MainApplication(IntPtr handle, JniHandleOwnership ownership) : MauiApplication(handle, ownership)
{
    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}

// Drehen, Größe und Farbschema ändern die Oberfläche nur, sie soll nicht neu entstehen.
[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, Exported = true, LaunchMode = LaunchMode.SingleTask, WindowSoftInputMode = Android.Views.SoftInput.AdjustResize,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.FontScale)]
public sealed class MainActivity : MauiAppCompatActivity, IOnApplyWindowInsetsListener
{
    private static AndroidDevice Device => IPlatformApplication.Current!.Services.GetRequiredService<AndroidDevice>();

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        ViewCompat.SetOnApplyWindowInsetsListener(FindViewById(Android.Resource.Id.Content)!, this);
        Device.OnIntent(Intent);
    }

    /// <summary>Hält die Oberfläche frei von Leisten, Kameraloch und Tastatur.</summary>
    public Insets? OnApplyWindowInsets(View? view, Insets? insets)
    {
        var free = insets!.GetInsets(Insets.Type.SystemBars() | Insets.Type.DisplayCutout() | Insets.Type.Ime())!;
        view!.SetPadding(free.Left, free.Top, free.Right, free.Bottom);
        return Insets.Consumed;
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        Device.OnIntent(intent);
    }

    protected override void OnStart()
    {
        base.OnStart();
        Device.SetActive(true);
    }

    protected override void OnResume()
    {
        base.OnResume();
        Device.OnResume();
    }

    protected override void OnStop()
    {
        base.OnStop();
        Device.SetActive(false);
    }
}
