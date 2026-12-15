using Microsoft.UI.Xaml;

namespace Meridian.GlassSpikes;

public partial class App : Application
{
    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var mode = Environment.GetCommandLineArgs().Any(a => a == "--s2")
            ? ProbeMode.S2
            : ProbeMode.S1;
        new ProbeWindow(mode).Activate();
    }
}
