using Diduny.Win.Core.Logging;
using Diduny.Win.Core.PasteMark;
using Diduny.Win.Native.Input;
using Diduny.Win.Native.Overlay;
using Microsoft.UI.Dispatching;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.UI.ViewManagement;

namespace Diduny.Win.PasteMark;

/// <summary>
/// <see cref="IPasteMarkSurface"/> over the layered <see cref="PasteMarkWindow"/> and the keyboard hook (spec 10
/// section 14.3). Reduce motion is Windows "Animation effects" (spec 06 section 5.6). Create and use on the UI thread.
/// </summary>
internal sealed class PasteMarkOverlay : IPasteMarkSurface, IDisposable
{
    private const int LogoSize = 64;

    private readonly DispatcherQueue dispatcher;
    private readonly Func<KeyboardHook?> hook;
    private readonly UISettings uiSettings = new();
    private uint[]? logo;
    private PasteMarkWindow? window;

    public PasteMarkOverlay(DispatcherQueue dispatcher, Func<KeyboardHook?> hook)
    {
        this.dispatcher = dispatcher;
        this.hook = hook;
        _ = LoadLogoAsync();
    }

    /// <summary>Set after creation: the typing clears go to it.</summary>
    public PasteMarkController? Controller { get; set; }

    public bool ReduceMotion => !uiSettings.AnimationsEnabled;

    public void Show(CaretRect caret)
    {
        window ??= new PasteMarkWindow(logo, LogoSize);
        window.Show(caret, ReduceMotion);
    }

    public void Done() => window?.Done();

    public void Glide(CaretRect caret, TimeSpan duration) => window?.Glide(caret, duration);

    public void Pulse() => window?.Pulse();

    public void FadeOut(TimeSpan duration) => window?.FadeOut(duration);

    public void Hide() => window?.Hide();

    public void WatchTyping(bool on)
    {
        if (hook() is { } h)
        {
            h.TypingObserver = on ? ctrlHeld => dispatcher.TryEnqueue(() => Controller?.OnKeyDown(ctrlHeld)) : null;
        }
    }

    public void Dispose() => window?.Dispose();

    /// <summary>The app logo as premultiplied BGRA (Assets/logo-64.png, as the edge panel header).</summary>
    private async Task LoadLogoAsync()
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(Path.Combine(AppContext.BaseDirectory, "Assets", "logo-64.png"));
            using var stream = await file.OpenReadAsync();
            var decoder = await BitmapDecoder.CreateAsync(stream);
            var transform = new BitmapTransform { ScaledWidth = LogoSize, ScaledHeight = LogoSize, InterpolationMode = BitmapInterpolationMode.Fant };
            var data = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
            var bytes = data.DetachPixelData();
            var pixels = new uint[LogoSize * LogoSize];
            Buffer.BlockCopy(bytes, 0, pixels, 0, Math.Min(bytes.Length, pixels.Length * 4));
            dispatcher.TryEnqueue(() => logo = pixels);
        }
        catch (Exception ex)
        {
            Log.Ui.Warning($"paste mark logo not loaded {Log.Error(ex)}");
        }
    }
}
