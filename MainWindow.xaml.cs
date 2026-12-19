using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ChurchTimer;

public class Session : INotifyPropertyChanged
{
    private string _name = "";
    private int _minutes;
    private int _seconds;
    private bool _isActive;

    public string Name
    {
        get => _name;
        set { _name = value; Notify(nameof(Name)); }
    }

    public int Minutes
    {
        get => _minutes;
        set { _minutes = value; Notify(nameof(Minutes)); Notify(nameof(TimeDisplay)); }
    }

    public int Seconds
    {
        get => _seconds;
        set { _seconds = value; Notify(nameof(Seconds)); Notify(nameof(TimeDisplay)); }
    }

    [JsonIgnore]
    public string TimeDisplay => $"{Minutes:00}:{Seconds:00}";

    [JsonIgnore]
    public bool IsActive
    {
        get => _isActive;
        set { _isActive = value; Notify(nameof(IsActive)); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Notify(string property) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}

public partial class MainWindow : Window
{
    // ----- Settings you may want to tweak -----
    private const double AmberAtSeconds = 60;   // digits turn amber at/below this
    private const double RedAtSeconds = 30;     // digits turn red at/below this
    private const int FlashSeconds = 15;        // how long to blink at 00:00
    // ------------------------------------------

    private static readonly Brush AmberBrush = new SolidColorBrush(Color.FromRgb(255, 179, 0));
    private static readonly Brush RedBrush = new SolidColorBrush(Color.FromRgb(255, 59, 48));

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly DispatcherTimer _flashTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly DispatcherTimer _displayDebounce = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private TimeSpan _total = TimeSpan.FromMinutes(5);
    private TimeSpan _remaining = TimeSpan.FromMinutes(5);   // negative = counting up past zero
    private DateTime _endTime;
    private bool _running;

    private DateTime _flashUntil;
    private bool _flashOn = true;
    private bool _zeroAlerted;

    private OutputWindow? _projector;   // full-screen on the second display
    private OutputWindow? _preview;     // windowed mirror on this screen
    private string _message = "";
    private AppSettings _settings = new();
    private Brush _normalBrush = Brushes.White;
    private Brush _outBrush = Brushes.White;

    private static readonly string SessionsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "ChurchTimer", "sessions.json");
    private readonly ObservableCollection<Session> _sessions = new();
    private Session? _active;

    private readonly DispatcherTimer _clockTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private string _clockText = "";

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly AppKeys _keys = AppKeys.Load();
    private readonly PassageCache _cache = new();
    private readonly ApiBibleSource _api;
    private readonly EsvSource _esv;
    private readonly FumsReporter _fums;
    private readonly BibleService _bible;
    private int _lookupSeq;
    private int _sizeLevel = ScripturePaging.DefaultLevel;     // index into ScripturePaging.CharBudgets
    private List<List<VerseText>> _pages = new();               // the screens of the passage on the projector
    private int _pageIndex;
    private BibleRef? _lookedUpRef;          // the reference behind what is in the preview
    private BibleRef? _shownRef;             // the reference behind what is on the projector
    private int _clockTicks;
    private string _version = "KJV";
    private ScriptureResult? _lookedUp;   // what is in the scripture preview panel
    private ScriptureResult? _shown;      // what is on the projector (null = timer only)

    public MainWindow()
    {
        InitializeComponent();

        _api = new ApiBibleSource(_http, _keys);
        _fums = new FumsReporter(_http, _keys.DeviceId, AppPaths.Combine("fums-queue.json"));
        _esv = new EsvSource(_http, _keys);
        _bible = new BibleService(_api, _esv, _cache);

        _timer.Tick += Timer_Tick;
        _flashTimer.Tick += FlashTick;
        _displayDebounce.Tick += (s, e) => { _displayDebounce.Stop(); RefreshOutput(); };
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        PreviewKeyDown += Window_PreviewKeyDown;

        _settings = AppSettings.Load();
        _normalBrush = _settings.GetDigitBrush();
        AppTheme.Apply(_settings.Theme);

        Loaded += (s, e) => RefreshOutput();
        Closed += (s, e) =>
        {
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            CloseOutputs();
        };

        LoadSessions();
        SessionList.ItemsSource = _sessions;
        if (_sessions.Count > 0) LoadSession(_sessions[0], false);
        UpdateDisplay();

        _clockTimer.Tick += (s, e) => UpdateClock();
        _clockTimer.Start();
        UpdateClock();
        _ = _fums.FlushAsync();      // send usage reports that were waiting for a connection

        ShowTab("Sessions");
        UpdateVersionChips();
    }

    // ---------- Keyboard shortcuts ----------

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            BackToTimer();
            e.Handled = true;
            return;
        }

        if (Keyboard.FocusedElement is TextBoxBase) return;      // typing in a text field
        if (Keyboard.Modifiers != ModifierKeys.None) return;

        // 1, 2, 3, 4 pick KJV, NKJV, NIV, ESV (when the Scripture tab is open or a passage is showing).
        bool digit = e.Key >= Key.D1 && e.Key <= Key.D4;
        bool pad = e.Key >= Key.NumPad1 && e.Key <= Key.NumPad4;
        if ((digit || pad) && (_shown != null || ScripturePanel.IsVisible))
        {
            e.Handled = true;
            if (!e.IsRepeat)
            {
                int n = digit ? e.Key - Key.D1 : e.Key - Key.NumPad1;
                _ = SelectVersionAsync(BibleService.Versions[n]);
            }
            return;
        }

        // While a passage is on the projector, Right/Page Down and Left/Page Up step through it.
        if (e.Key is Key.Right or Key.Left or Key.PageDown or Key.PageUp)
        {
            if (_shown == null) return;
            e.Handled = true;
            if (!e.IsRepeat) _ = StepAsync(e.Key is Key.Right or Key.PageDown ? 1 : -1);
            return;
        }

        if (e.Key is not (Key.Space or Key.N or Key.Up or Key.Down)) return;

        e.Handled = true;          // stops a focused button from also reacting to Space
        if (e.IsRepeat) return;    // holding a key down does nothing extra

        switch (e.Key)
        {
            case Key.Space: ToggleStartPause(); break;
            case Key.N: NextSession(); break;
            case Key.Up: Adjust(TimeSpan.FromMinutes(1)); break;
            case Key.Down: Adjust(TimeSpan.FromMinutes(-1)); break;
        }
    }

    // ---------- Clock ----------

    private void UpdateClock()
    {
        _clockText = DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture);
        ClockText.Text = _clockText;
        foreach (var o in Outputs()) o.SetClock(_clockText);
        if (++_clockTicks % 120 == 0) _ = _fums.FlushAsync();
    }

    // ---------- Left panel tabs ----------

    private void Tab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string tab) ShowTab(tab);
    }

    private void ShowTab(string tab)
    {
        bool scripture = tab == "Scripture";
        SessionsPanel.Visibility = scripture ? Visibility.Collapsed : Visibility.Visible;
        ScripturePanel.Visibility = scripture ? Visibility.Visible : Visibility.Collapsed;
        Highlight(TabSessions, !scripture);
        Highlight(TabScripture, scripture);
        if (scripture) RefInput.Focus();
    }

    // Marks a tab or version button as selected, using the current theme's accent colour.
    private static void Highlight(Button b, bool on)
    {
        if (on)
        {
            b.SetResourceReference(Control.BackgroundProperty, "Accent");
            b.SetResourceReference(Control.BorderBrushProperty, "Accent");
            b.SetResourceReference(Control.ForegroundProperty, "AccentText");
        }
        else
        {
            b.ClearValue(Control.BackgroundProperty);
            b.ClearValue(Control.BorderBrushProperty);
            b.ClearValue(Control.ForegroundProperty);
        }
    }

    // ---------- Scripture ----------

    private async void Version_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string v) await SelectVersionAsync(v);
    }

    // Switches version. If a passage is on the projector, the same passage appears in the new
    // version right away, at the same place. If the new version can't be loaded (no key, no
    // connection and not prepared), the projector is left alone and the chips go back.
    private async Task SelectVersionAsync(string v)
    {
        string previous = _version;
        _version = v;
        UpdateVersionChips();

        if (_shown != null && _shownRef != null)
        {
            if (_shown.VersionCode == v) return;      // that version is already on screen

            int verse = _pages.Count > 0 && _pageIndex < _pages.Count && _pages[_pageIndex].Count > 0
                ? _pages[_pageIndex][0].Number
                : 0;

            bool ok = await LoadPassageAsync(_shownRef);
            if (ok && _shown != null)
            {
                PutOnScreen(_lookedUp!, startVerse: verse);
            }
            else if (!ok && _version == v)
            {
                _version = _shown?.VersionCode ?? previous;   // the screen still shows the old version
                UpdateVersionChips();
            }
            return;
        }

        // Nothing on the projector: just refresh the preview in the new version.
        if (RefInput.Text.Trim().Length > 0) await LookupAsync();
    }

    private void UpdateVersionChips()
    {
        Highlight(VerKJV, _version == "KJV");
        Highlight(VerNKJV, _version == "NKJV");
        Highlight(VerNIV, _version == "NIV");
        Highlight(VerESV, _version == "ESV");
    }

    private async void Lookup_Click(object sender, RoutedEventArgs e) => await LookupAsync();

    private async Task<bool> LookupAsync()
    {
        if (!ReferenceParser.TryParse(RefInput.Text, out var r, out var error) || r == null)
        {
            ShowScriptureError(error);
            return false;
        }
        return await LoadPassageAsync(r);
    }

    private async Task<bool> LoadPassageAsync(BibleRef r)
    {
        int seq = ++_lookupSeq;
        if (_version != "KJV") ScriptureHeader.Text = "Looking up...";

        var (result, error) = await _bible.GetAsync(_version, r);
        if (seq != _lookupSeq) return false;      // a newer lookup has started; ignore this one

        if (result == null)
        {
            ShowScriptureError(error);
            return false;
        }

        _lookedUp = result;
        _lookedUpRef = r;
        ScriptureHeader.Text = $"{result.Reference}  ({result.VersionCode})";
        FillPreview(result);
        RefInput.Text = result.Reference;     // shows how the reference was understood
        _fums.Report(result.FumsToken);
        return true;
    }

    private void ShowScriptureError(string message)
    {
        _lookedUp = null;
        ScriptureHeader.Text = message;
        ScripturePreview.Inlines.Clear();
    }

    private void FillPreview(ScriptureResult r)
    {
        ScripturePreview.Inlines.Clear();
        bool numbered = r.Verses.Count > 1;
        foreach (var v in r.Verses)
        {
            if (numbered)
            {
                ScripturePreview.Inlines.Add(new Run(v.Number + "\u00A0")
                {
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    BaselineAlignment = BaselineAlignment.Superscript
                });
            }
            ScripturePreview.Inlines.Add(new Run(v.Text + " "));
        }
    }

    private async void ShowOnScreen_Click(object sender, RoutedEventArgs e)
    {
        if (await LookupAsync()) PutOnScreen(_lookedUp!);
    }

    private void PutOnScreen(ScriptureResult r, bool startAtEnd = false, int startVerse = 0)
    {
        _shown = r;
        _shownRef = _lookedUpRef;
        _pages = ScripturePaging.Paginate(r.Verses, ScripturePaging.CharBudgets[_sizeLevel]);
        int index = startVerse > 0 ? ScripturePaging.PageContaining(_pages, startVerse)
                  : startAtEnd ? _pages.Count - 1
                  : 0;
        ShowPage(index);
        _fums.Report(r.FumsToken);
    }

    private void ShowPage(int index)
    {
        if (_shown == null || _pages.Count == 0) return;
        _pageIndex = Math.Clamp(index, 0, _pages.Count - 1);
        foreach (var o in Outputs()) ShowCurrentPageOn(o);
        UpdateScriptureStatus();
    }

    private void ShowCurrentPageOn(OutputWindow o, bool animate = true)
    {
        if (_shown == null || _pages.Count == 0) return;
        var page = _pages[Math.Clamp(_pageIndex, 0, _pages.Count - 1)];
        bool multiple = _pages.Count > 1;
        string reference = ScripturePaging.PageReference(_shown, page, multiple);
        string note = multiple ? $"{_pageIndex + 1} of {_pages.Count}" : "";
        o.ShowScripture(_shown, reference, page, note, animate);
    }

    private void UpdateScriptureStatus()
    {
        if (_shown == null)
        {
            ScriptureStatus.Text = "Projector: timer only";
            return;
        }

        string where = _pages.Count > 1 ? $", screen {_pageIndex + 1} of {_pages.Count}" : "";
        ScriptureStatus.Text = $"Projector: {_shown.Reference} ({_shown.VersionCode}){where}. " +
                               $"Text size {ScripturePaging.CharBudgets.Length - _sizeLevel} of {ScripturePaging.CharBudgets.Length}.";
    }

    private void BiggerText_Click(object sender, RoutedEventArgs e) => ChangeTextSize(-1);
    private void SmallerText_Click(object sender, RoutedEventArgs e) => ChangeTextSize(1);

    // Re-splits the passage on screen, staying near the verse that is showing now.
    private void ChangeTextSize(int delta)
    {
        _sizeLevel = Math.Clamp(_sizeLevel + delta, 0, ScripturePaging.CharBudgets.Length - 1);
        if (_shown == null)
        {
            UpdateScriptureStatus();
            return;
        }

        int verse = _pages.Count > 0 && _pages[_pageIndex].Count > 0 ? _pages[_pageIndex][0].Number : 0;
        _pages = ScripturePaging.Paginate(_shown.Verses, ScripturePaging.CharBudgets[_sizeLevel]);
        ShowPage(ScripturePaging.PageContaining(_pages, verse));
    }

    private void BackToTimer_Click(object sender, RoutedEventArgs e) => BackToTimer();

    private void BackToTimer()
    {
        _shown = null;
        _shownRef = null;
        foreach (var o in Outputs()) o.HideScripture();
        UpdateScriptureStatus();
    }

    private async void RefInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        bool ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        bool ok = await LookupAsync();
        if (ok && ctrl) PutOnScreen(_lookedUp!);
    }

    private async void PrevVerse_Click(object sender, RoutedEventArgs e) => await StepAsync(-1);
    private async void NextVerse_Click(object sender, RoutedEventArgs e) => await StepAsync(1);

    // On the projector: step through the screens of the passage first, then move on to the
    // next (or previous) passage of the same length.
    private async Task StepAsync(int direction)
    {
        if (_shown != null)
        {
            int target = _pageIndex + direction;
            if (target >= 0 && target < _pages.Count)
            {
                ShowPage(target);
                return;
            }
        }
        await ShiftPassageAsync(direction);
    }

    private async Task ShiftPassageAsync(int direction)
    {
        var current = _shown ?? _lookedUp;
        if (current == null) return;

        var next = ReferenceParser.Shift(current, direction);
        if (next == null) return;
        if (!await LoadPassageAsync(next)) return;
        if (_shown != null) PutOnScreen(_lookedUp!, startAtEnd: direction < 0);
    }

    private void Prepare_Click(object sender, RoutedEventArgs e)
    {
        new PrepareWindow(_bible) { Owner = this }.ShowDialog();
    }

    private async void ScriptureSettings_Click(object sender, RoutedEventArgs e)
    {
        new ScriptureSettingsWindow(_keys, _api, _esv, _cache) { Owner = this }.ShowDialog();
        await _fums.FlushAsync();
    }

    // ---------- Screen message ----------

    private void SetMessage(string text)
    {
        _message = (text ?? "").Trim();
        MessageStatus.Text = _message.Length == 0
            ? "Screen message: none"
            : $"Screen message: {_message}";
        foreach (var o in Outputs()) o.SetMessage(_message);
    }

    private void ShowMessage_Click(object sender, RoutedEventArgs e) => SetMessage(MessageInput.Text);

    private void ClearMessage_Click(object sender, RoutedEventArgs e)
    {
        SetMessage("");
        MessageInput.Text = "";
    }

    private void MessageInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            SetMessage(MessageInput.Text);
            e.Handled = true;
        }
    }

    // ---------- Sessions ----------

    private void LoadSessions()
    {
        try
        {
            if (File.Exists(SessionsPath))
            {
                var list = JsonSerializer.Deserialize<System.Collections.Generic.List<Session>>(
                    File.ReadAllText(SessionsPath));
                if (list != null)
                    foreach (var s in list) _sessions.Add(s);
            }
        }
        catch { }

        if (_sessions.Count == 0)
        {
            _sessions.Add(new Session { Name = "Praise & Worship", Minutes = 20 });
            _sessions.Add(new Session { Name = "Announcements", Minutes = 5 });
            _sessions.Add(new Session { Name = "Sermon", Minutes = 40 });
            _sessions.Add(new Session { Name = "Offering", Minutes = 10 });
            SaveSessions();
        }
    }

    private void SaveSessions()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SessionsPath)!);
            File.WriteAllText(SessionsPath,
                JsonSerializer.Serialize(_sessions, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    // Loads a session into the timer. Only called from Play / Next, never from a plain click.
    private void LoadSession(Session s, bool start)
    {
        Stop();
        if (_active != null) _active.IsActive = false;
        _active = s;
        s.IsActive = true;
        _total = new TimeSpan(0, s.Minutes, s.Seconds);
        _remaining = _total;
        SessionNameText.Text = $"Now: {s.Name}";
        SetMessage("");      // a new session starts with a clean screen
        UpdateDisplay();
        if (start) Start();
    }

    private void PlaySession_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not Session s) return;

        if (ReferenceEquals(s, _active))
        {
            // Already the loaded session: never restart it. Resume if it isn't running.
            if (!_running)
            {
                Start();
                UpdateDisplay();
            }
            return;
        }
        LoadSession(s, true);
    }

    private void Next_Click(object sender, RoutedEventArgs e) => NextSession();

    private void NextSession()
    {
        int i = _active == null ? -1 : _sessions.IndexOf(_active);
        if (i + 1 < _sessions.Count) LoadSession(_sessions[i + 1], false);
    }

    private void AddSession_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new EditSessionWindow("New session", 5, 0, true) { Owner = this };
        if (dlg.ShowDialog() != true) return;

        _sessions.Add(new Session
        {
            Name = dlg.ResultName,
            Minutes = dlg.ResultMinutes,
            Seconds = dlg.ResultSeconds
        });
        SaveSessions();
    }

    private void EditSession_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not Session s) return;

        var dlg = new EditSessionWindow(s.Name, s.Minutes, s.Seconds, false) { Owner = this };
        if (dlg.ShowDialog() != true) return;     // Cancel: nothing changes

        if (dlg.DeleteRequested)
        {
            var answer = MessageBox.Show(this, $"Delete \"{s.Name}\"?", "Delete session",
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return;
            if (ReferenceEquals(s, _active)) _active = null;
            _sessions.Remove(s);
            SaveSessions();
            return;
        }

        ApplySessionEdit(s, dlg.ResultName, dlg.ResultMinutes, dlg.ResultSeconds);
    }

    private void ApplySessionEdit(Session s, string name, int m, int sec)
    {
        bool timeChanged = m != s.Minutes || sec != s.Seconds;

        if (ReferenceEquals(s, _active))
        {
            if (timeChanged)
            {
                // Keep elapsed time: shift what's remaining by the change in length.
                var newTotal = new TimeSpan(0, m, sec);
                Adjust(newTotal - _total);
                _total = newTotal;
            }
            SessionNameText.Text = $"Now: {name}";
        }

        s.Name = name;
        s.Minutes = m;
        s.Seconds = sec;
        SaveSessions();
    }

    // ---------- Display / output handling ----------

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _displayDebounce.Stop();
            _displayDebounce.Start();
        });
    }

    private void ApplyAppearance(AppSettings s)
    {
        _settings = s;
        _normalBrush = s.GetDigitBrush();
        foreach (var o in Outputs()) o.ApplyAppearance(s.FontFamily, s.GetBackgroundBrush());
        UpdateDisplay();
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        var original = _settings.Clone();
        var dlg = new SettingsWindow(original.Clone(), ApplyAppearance) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            ApplyAppearance(dlg.Result);
            dlg.Result.Save();
        }
        else
        {
            ApplyAppearance(original);     // Cancel: back to how it was
        }
    }

    // The projector window and the preview window both mirror the timer.
    private System.Collections.Generic.IEnumerable<OutputWindow> Outputs()
    {
        if (_projector != null) yield return _projector;
        if (_preview != null) yield return _preview;
    }

    private OutputWindow CreateOutput()
    {
        var win = new OutputWindow();
        win.SetDisplay(TimeText.Text, _outBrush, TimeText.Opacity);
        win.SetMessage(_message);
        win.SetClock(_clockText);
        if (_shown != null) ShowCurrentPageOn(win, animate: false);
        win.ApplyAppearance(_settings.FontFamily, _settings.GetBackgroundBrush());
        win.Closed += (s, e) =>
        {
            if (ReferenceEquals(_projector, s)) _projector = null;
            if (ReferenceEquals(_preview, s)) _preview = null;
        };
        return win;
    }

    private void CloseProjector()
    {
        var win = _projector;
        _projector = null;
        win?.Close();
    }

    private void ClosePreview()
    {
        var win = _preview;
        _preview = null;
        win?.Close();
    }

    private void CloseOutputs()
    {
        CloseProjector();
        ClosePreview();
    }

    private void RefreshOutput()
    {
        var secondary = System.Windows.Forms.Screen.AllScreens.FirstOrDefault(s => !s.Primary);
        CloseProjector();
        if (secondary != null)
        {
            _projector = CreateOutput();
            _projector.ShowFullScreenOn(secondary, VisualTreeHelper.GetDpi(this).DpiScaleX);
        }
    }

    // Preview is a windowed copy of the projector screen. It works with or without
    // a projector connected, and clicking it again closes it.
    private void Preview_Click(object sender, RoutedEventArgs e)
    {
        if (_preview != null)
        {
            ClosePreview();
            return;
        }
        _preview = CreateOutput();
        _preview.ShowPreview();
    }

    // ---------- Timer logic ----------

    private void Timer_Tick(object? sender, EventArgs e)
    {
        _remaining = _endTime - DateTime.UtcNow;
        if (_remaining <= TimeSpan.Zero && !_zeroAlerted)
        {
            _zeroAlerted = true;
            StartFlash();
        }
        UpdateDisplay();
    }

    private void StartFlash()
    {
        _flashUntil = DateTime.UtcNow.AddSeconds(FlashSeconds);
        _flashOn = true;
        _flashTimer.Start();
    }

    private void FlashTick(object? sender, EventArgs e)
    {
        if (DateTime.UtcNow >= _flashUntil)
        {
            _flashTimer.Stop();
            _flashOn = true;
        }
        else
        {
            _flashOn = !_flashOn;
        }
        UpdateDisplay();
    }

    private void Start()
    {
        _endTime = DateTime.UtcNow + _remaining;
        _running = true;
        _timer.Start();
        StartButton.Content = "Pause";
    }

    private void Stop()
    {
        if (_running) _remaining = _endTime - DateTime.UtcNow;
        _running = false;
        _timer.Stop();
        StartButton.Content = "Start";
    }

    private void ToggleStartPause()
    {
        if (_running) Stop(); else Start();
        UpdateDisplay();
    }

    private void StartPause_Click(object sender, RoutedEventArgs e) => ToggleStartPause();

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        Stop();
        _remaining = _total;
        UpdateDisplay();
    }

    private void Adjust(TimeSpan delta)
    {
        TimeSpan before = _running ? _endTime - DateTime.UtcNow : _remaining;
        TimeSpan after = before + delta;

        // Taking time away never pushes a countdown past zero; it just lands on 00:00.
        if (before >= TimeSpan.Zero && after < TimeSpan.Zero) after = TimeSpan.Zero;

        if (_running) _endTime = DateTime.UtcNow + after;
        _remaining = after;
        UpdateDisplay();
    }

    private void Plus_Click(object sender, RoutedEventArgs e) => Adjust(TimeSpan.FromMinutes(1));
    private void Minus_Click(object sender, RoutedEventArgs e) => Adjust(TimeSpan.FromMinutes(-1));

    private void UpdateDisplay()
    {
        // Back above zero: clear the alert so it can fire again later.
        if (_remaining > TimeSpan.Zero)
        {
            _zeroAlerted = false;
            if (_flashTimer.IsEnabled)
            {
                _flashTimer.Stop();
                _flashOn = true;
            }
        }

        string text;
        if (_remaining < TimeSpan.Zero)
        {
            int over = (int)Math.Floor(-_remaining.TotalSeconds);
            text = over == 0 ? "00:00" : $"+{over / 60:00}:{over % 60:00}";
        }
        else
        {
            int secs = (int)Math.Ceiling(_remaining.TotalSeconds);
            text = $"{secs / 60:00}:{secs % 60:00}";
        }

        // Warning colours once a session has started.
        bool started = _running || _remaining < _total;
        string? stateKey = null;      // control window (follows the app theme)
        Brush? stateBrush = null;     // projector (always bright)
        if (started)
        {
            if (_remaining.TotalSeconds <= RedAtSeconds)
            {
                stateKey = "Danger";
                stateBrush = RedBrush;
            }
            else if (_remaining.TotalSeconds <= AmberAtSeconds)
            {
                stateKey = "Warn";
                stateBrush = AmberBrush;
            }
        }

        double opacity = _flashOn ? 1.0 : 0.15;
        _outBrush = stateBrush ?? _normalBrush;

        TimeText.Text = text;
        TimeText.Foreground = AppTheme.Get(stateKey ?? "Text");
        TimeText.Opacity = opacity;
        foreach (var o in Outputs()) o.SetDisplay(text, _outBrush, opacity);
        UpdateProgress(stateKey);
    }

    private void UpdateProgress(string? stateKey)
    {
        double fraction = _total.TotalSeconds > 0
            ? Math.Clamp(_remaining.TotalSeconds / _total.TotalSeconds, 0, 1)
            : 0;
        ProgressFill.Width = ProgressTrack.ActualWidth * fraction;
        ProgressFill.Background = AppTheme.Get(stateKey ?? "Accent");
    }

    private void ProgressTrack_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateDisplay();

    private void ThemeDot_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not string name) return;
        _settings.Theme = name;
        AppTheme.Apply(name);
        _settings.Save();
        UpdateDisplay();
    }

    private void QuickMessage_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button b || b.Content is not string text) return;
        MessageInput.Text = text;
        SetMessage(text);
    }
}
