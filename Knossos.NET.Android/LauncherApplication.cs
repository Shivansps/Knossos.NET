using Android.Runtime;
using Avalonia;
using Avalonia.Android;

namespace Knossos.NET.Android;

[global::Android.App.Application]
public class LauncherApplication : AvaloniaAndroidApplication<App>
{
    protected LauncherApplication(nint javaReference, JniHandleOwnership transfer)
        : base(javaReference, transfer)
    {
    }

    public override void OnCreate()
    {
        // The game and flag query run in separate processes with native activities.
        if (ProcessName == PackageName)
            base.OnCreate();
    }

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder) =>
        base.CustomizeAppBuilder(builder).WithInterFont();
}
