using Diduny.Win.Core.Billing;
using Diduny.Win.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Velopack;

namespace Diduny.Win;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // Velopack must run first: install, update and uninstall hooks exit the process here.
        // P10 CLI (spec 15 section 5): bin\diduny.exe goes into the user PATH on install and update, and out on uninstall.
        VelopackApp.Build()
            .OnAfterInstallFastCallback(_ => CommandLineTool.OnInstalledOrUpdated(isUpdate: false))
            .OnAfterUpdateFastCallback(_ => CommandLineTool.OnInstalledOrUpdated(isUpdate: true))
            .OnBeforeUninstallFastCallback(_ => CommandLineTool.OnUninstalling())
            .Run();

        // Dev and test builds: the demo harnesses run beside a running Diduny (their own single-instance scope);
        // an isolated panel demo (--demo-root) gets a scope of its own per process.
        var devBuild = Core.Settings.AppChannelExtensions.AllowsEndpointOverride(AppInfo.Channel);
        var isolated = devBuild && EdgePanel.EdgePanelDemo.IsolatedRoot(args) is not null;
        var demo = devBuild && (Diduny.Win.Main.MainWindowDemo.IsRequested(args) || Onboarding.OnboardingDemo.IsRequested(args));
        using var instance = SingleInstance.Acquire(AppInfo.Channel, isolated ? $"demo-{Environment.ProcessId}" : demo ? "demo" : null);
        if (!instance.IsFirst)
        {
            // Another Diduny runs for this channel: hand it the diduny:// link (or ask it to show its window), then exit.
            instance.SignalFirst(DeepLink.Find(args));
            return 0;
        }

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(p =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = p;
            _ = new App(instance, args);
        });
        return 0;
    }
}
