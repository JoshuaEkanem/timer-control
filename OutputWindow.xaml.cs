using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace ChurchTimer;

public partial class OutputWindow : Window
{
    private static readonly Brush VerseNumberBrush = new SolidColorBrush(Color.FromRgb(255, 213, 79));

    public OutputWindow()
    {
        InitializeComponent();
        SizeChanged += (s, e) => ApplySizes();
        ApplySizes();
    }

    // Keeps the small text proportional to the window, so the preview window and the
    // projector both look right.
    private void ApplySizes()
    {
        double h = ActualHeight > 0 ? ActualHeight : Height;
        ClockText.FontSize = Math.Max(14, h * 0.04);
        RefText.FontSize = Math.Max(16, h * 0.05);
        NoticeText.FontSize = Math.Max(10, h * 0.018);
        MessageText.FontSize = Math.Max(16, h * 0.055);
    }

    public void SetDisplay(string text, Brush color, double opacity)
    {
        TimeText.Text = text;
        TimeText.Foreground = color;
        TimeText.Opacity = opacity;
    }

    public void SetClock(string text) => ClockText.Text = text;

    public void SetMessage(string text)
    {
        MessageText.Text = text;
        MessageText.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    // Scripture mode: the timer shrinks to a band at the top (and keeps counting),
    // the passage fills the rest of the screen. A long passage is shown one screen at a time.
    public void ShowScripture(ScriptureResult r, string reference, IReadOnlyList<VerseText> verses, string pageNote)
    {
        RefText.Text = $"{reference}  ({r.VersionCode})" + (pageNote.Length > 0 ? $"   |   {pageNote}" : "");
        NoticeText.Text = r.Notice;
        NoticeText.Visibility = string.IsNullOrWhiteSpace(r.Notice) ? Visibility.Collapsed : Visibility.Visible;

        ScriptureText.Inlines.Clear();
        bool numbered = r.Verses.Count > 1;
        foreach (var v in verses)
        {
            if (numbered)
            {
                ScriptureText.Inlines.Add(new Run(v.Number + "\u00A0")
                {
                    FontSize = 30,
                    Foreground = VerseNumberBrush,
                    BaselineAlignment = BaselineAlignment.Superscript
                });
            }
            ScriptureText.Inlines.Add(new Run(v.Text + " "));
        }

        TimerRow.Height = new GridLength(0.2, GridUnitType.Star);
        ScriptureRow.Height = new GridLength(0.8, GridUnitType.Star);
        ScripturePanel.Visibility = Visibility.Visible;
    }

    // Back to the full-screen timer.
    public void HideScripture()
    {
        ScripturePanel.Visibility = Visibility.Collapsed;
        ScriptureRow.Height = new GridLength(0);
        TimerRow.Height = new GridLength(1, GridUnitType.Star);
    }

    public void ApplyAppearance(string fontFamily, Brush background)
    {
        Background = background;
        TimeText.FontFamily = new System.Windows.Media.FontFamily(fontFamily);
    }

    public void ShowPreview()
    {
        Show();
    }

    public void ShowFullScreenOn(System.Windows.Forms.Screen screen, double dpiScale)
    {
        var b = screen.Bounds;
        WindowStartupLocation = WindowStartupLocation.Manual;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Cursor = System.Windows.Input.Cursors.None;
        Width = 200;
        Height = 200;
        // Place a small window in the middle of the target screen, then maximize it
        // so Windows stretches it to fill exactly that screen.
        Left = (b.Left + b.Width / 2.0) / dpiScale - 100;
        Top = (b.Top + b.Height / 2.0) / dpiScale - 100;
        Show();
        WindowState = WindowState.Maximized;
    }
}
