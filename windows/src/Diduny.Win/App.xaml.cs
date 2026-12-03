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
        host = new AppHost(instance, launchArgs);
        host.Start();
    }
}
