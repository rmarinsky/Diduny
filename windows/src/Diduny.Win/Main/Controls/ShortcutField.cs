using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Diduny.Win.Main.Controls;

/// <summary>
/// Port of: ShortcutField (Diduny/Features/DesignSystem/ShortcutField.swift) with the recorder over it
/// (ShortcutRecorderOverlay). A keycap-like button with the keys; a click starts recording, the field then reads
/// "Press keys..." until the keys come or the field loses focus. Off: the keys stay and the field is dimmed.
/// </summary>
public sealed partial class ShortcutField : Button
{
    private string keysText = string.Empty;
    private string recordingText = string.Empty;
    private bool isRecording;

    public ShortcutField()
    {
        MinWidth = 58;
        MinHeight = 26;
        Padding = new Thickness(10, 3, 10, 4);
        BorderThickness = new Thickness(1);
        CornerRadius = (CornerRadius)Application.Current.Resources["FieldRadius"];
        FontWeight = FontWeights.SemiBold;
        FontSize = (double)Application.Current.Resources["ContentFontSize"];
        HorizontalAlignment = HorizontalAlignment.Left;
        Loaded += (_, _) => Restyle();
        ActualThemeChanged += (_, _) => Restyle();
        IsEnabledChanged += (_, _) => Opacity = IsEnabled ? 1 : 0.45;
        Click += (_, _) =>
        {
            if (!isRecording)
            {
                RecordRequested?.Invoke();
            }
        };
        LostFocus += (_, _) =>
        {
            if (isRecording)
            {
                CancelRequested?.Invoke();
            }
        };
    }

    /// <summary>The user clicked the field: start recording.</summary>
    public event Action? RecordRequested;

    /// <summary>The field lost focus while recording: keep the old keys.</summary>
    public event Action? CancelRequested;

    public void SetTexts(string keys, string recording, string accessibleName)
    {
        keysText = keys;
        recordingText = recording;
        AutomationProperties.SetName(this, accessibleName);
        Update();
    }

    public bool IsRecording
    {
        get => isRecording;
        set
        {
            isRecording = value;
            Update();
        }
    }

    private void Update()
    {
        Content = isRecording ? recordingText : keysText;
        AutomationProperties.SetItemStatus(this, isRecording ? recordingText : keysText);
        Restyle();
    }

    private void Restyle()
    {
        Background = ThemeBrushes.Get(this, isRecording ? "TintBrush" : "CardBrush");
        BorderBrush = ThemeBrushes.Get(this, isRecording ? "AccentBrush" : "LineBrush");
        Foreground = ThemeBrushes.Get(this, isRecording ? "AccentTextBrush" : "TextBrush");
    }
}
