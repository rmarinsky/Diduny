using Diduny.Win.Services;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace Diduny.Win;

/// <summary>
/// P0 shell of the main window (spec 05 sections 1.1 and 6): 1000 x 680 epx minimum, centred on first open, caption
/// buttons on the right, content under the title bar, Close hides to the tray. The pages come in P1.
/// </summary>
public sealed partial class MainWindow : Window
{
    private const int MinWidth = 1000;
    private const int MinHeight = 680;

    public MainWindow(Localizer strings)
    {
        InitializeComponent();
        Title = strings["AppName"];
        Placeholder.Text = strings["Main_Placeholder"];
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(Sidebar);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Diduny.ico"));

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = MinWidth;
            presenter.PreferredMinimumHeight = MinHeight;
        }

        var scale = Content.XamlRoot?.RasterizationScale ?? 1.0;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var w = (int)(MinWidth * scale);
        var h = (int)(MinHeight * scale);
        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(area.X + ((area.Width - w) / 2), area.Y + ((area.Height - h) / 2), w, h));

        AppWindow.Closing += OnClosing;
    }

    /// <summary>Set when the app exits from the tray: the window then really closes.</summary>
    public bool IsExiting { get; set; }

    /// <summary>The window hid instead of closing.</summary>
    public event Action? HiddenToTray;

    public void ShowAndActivate()
    {
        AppWindow.Show();
        Activate();
    }

    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (IsExiting)
        {
            return;
        }

        // Spec 05 section 6.2: cancel the close, hide; recording, hotkeys and the tray keep working.
        args.Cancel = true;
        sender.Hide();
        HiddenToTray?.Invoke();
    }
}
