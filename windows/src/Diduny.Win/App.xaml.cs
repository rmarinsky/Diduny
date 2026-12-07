using Diduny.Win.Services;
using Microsoft.UI.Xaml;

namespace Diduny.Win;

public partial class App : Application
{
    private readonly SingleInstance instance;
    private readonly string[] launchArgs;
    private AppHost? host;

    public App(SingleInstance instance, string[] args)
    {
        this.instance = instance;
        launchArgs = args;
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // Dev and test builds: --main-demo shows the main window on fakes, with no tray, hook or dictation.
        if (Core.Settings.AppChannelExtensions.AllowsEndpointOverride(AppInfo.Channel) && Main.MainWindowDemo.IsRequested(launchArgs))
        {
            Main.MainWindowDemo.Show(launchArgs);
            return;
        }

        // Dev and test builds: --onboarding-demo shows the setup guide on fakes, with no tray, hook or dictation.
        if (Core.Settings.AppChannelExtensions.AllowsEndpointOverride(AppInfo.Channel) && Onboarding.OnboardingDemo.IsRequested(launchArgs))
        {
            Onboarding.OnboardingDemo.Show(launchArgs);
            return;
        }

        host = new AppHost(instance, launchArgs);
        host.Start();
    }
}
