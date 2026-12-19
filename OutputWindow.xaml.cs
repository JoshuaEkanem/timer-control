using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ChurchTimer;

public partial class OutputWindow : Window
{
    // How long the picture fades out and back in when switching between timer and scripture.
    private const int FadeOutMs = 180;
    private const int FadeInMs = 300;

    private static readonly Brush VerseNumberBrush = new SolidColorBrush(Color.FromRgb(255, 213, 79));

    private sealed record Shown(ScriptureResult Result, string Reference, IReadOnlyList<VerseText> Verses, string PageNote);

    private Shown? _current;                // what the scripture area should show right now
    private bool _scriptureVisible;         // scripture mode is on (or about to be)
    private bool _transitioning;            // fading out, layout not changed yet
    private int _transitionId;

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
    // Switching from the timer fades out, changes the layout, and fades back in. Changing the
    // passage while scripture is already showing (next screen, another version) is instant.
    public void ShowScripture(ScriptureResult r, string reference, IReadOnlyList<VerseText> verses,
                              string pageNote, bool animate = true)
    {
        _current = new Shown(r, reference, verses, pageNote);

        if (_scriptureVisible)
        {
            if (!_transitioning) RenderScripture();   // otherwise the pending change shows the latest
            return;
        }

        _scriptureVisible = true;
        if (animate) Transition(RenderScripture);
        else RenderScripture();
    }

    // Back to the full-screen timer.
    public void HideScripture(bool animate = true)
    {
        _current = null;
        if (!_scriptureVisible) return;

        _scriptureVisible = false;
        if (animate) Transition(RenderTimerOnly);
        else RenderTimerOnly();
    }

    private void RenderScripture()
    {
        if (_current == null) return;
        var c = _current;

        RefText.Text = $"{c.Reference}  ({c.Result.VersionCode})" + (c.PageNote.Length > 0 ? $"   |   {c.PageNote}" : "");
        NoticeText.Text = c.Result.Notice;
        NoticeText.Visibility = string.IsNullOrWhiteSpace(c.Result.Notice) ? Visibility.Collapsed : Visibility.Visible;

        ScriptureText.Inlines.Clear();
        bool numbered = c.Result.Verses.Count > 1;
        foreach (var v in c.Verses)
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

    private void RenderTimerOnly()
    {
        ScripturePanel.Visibility = Visibility.Collapsed;
        ScriptureRow.Height = new GridLength(0);
        TimerRow.Height = new GridLength(1, GridUnitType.Star);
    }

    // Fade the whole picture out, make the change while nothing is visible, fade back in.
    // If another change arrives meanwhile, only the newest one is applied.
    private void Transition(Action change)
    {
        int id = ++_transitionId;
        _transitioning = true;

        var fadeOut = new DoubleAnimation(0, TimeSpan.FromMilliseconds(FadeOutMs))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
        };
        fadeOut.Completed += (s, e) =>
        {
            if (id != _transitionId) return;       // a newer change has taken over

            change();
            _transitioning = false;

            var fadeIn = new DoubleAnimation(1, TimeSpan.FromMilliseconds(FadeInMs))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            fadeIn.Completed += (s2, e2) =>
            {
                if (id != _transitionId) return;
                ContentRoot.BeginAnimation(UIElement.OpacityProperty, null);   // release the animation
                ContentRoot.Opacity = 1;
            };
            ContentRoot.BeginAnimation(UIElement.OpacityProperty, fadeIn);
        };
        ContentRoot.BeginAnimation(UIElement.OpacityProperty, fadeOut);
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
