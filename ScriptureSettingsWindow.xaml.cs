using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using System.Windows;

namespace ChurchTimer;

public partial class ScriptureSettingsWindow : Window
{
    private readonly AppKeys _keys;
    private readonly ApiBibleSource _api;
    private readonly EsvSource _esv;
    private readonly PassageCache _cache;

    public ScriptureSettingsWindow(AppKeys keys, ApiBibleSource api, EsvSource esv, PassageCache cache)
    {
        InitializeComponent();
        _keys = keys;
        _api = api;
        _esv = esv;
        _cache = cache;

        KeyStatus.Text =
            (_api.HasKey ? "API.Bible key saved." : "No API.Bible key yet.") + "   " +
            (_esv.HasKey ? "ESV key saved." : "No ESV key yet.");
        FillAbout();
    }

    private async void SaveTest_Click(object sender, RoutedEventArgs e)
    {
        string typedApi = KeyBox.Password.Trim();
        string typedEsv = EsvKeyBox.Password.Trim();

        if (typedApi.Length > 0)
        {
            _keys.ApiBibleKey = typedApi;
            _keys.BibleIds.Clear();         // look the Bibles up again with the new key
            KeyBox.Clear();
        }
        if (typedEsv.Length > 0)
        {
            _keys.EsvKey = typedEsv;
            EsvKeyBox.Clear();
        }
        if (typedApi.Length > 0 || typedEsv.Length > 0) _keys.Save();

        if (!_api.HasKey && !_esv.HasKey)
        {
            KeyStatus.Text = "Paste a key first.";
            return;
        }

        SaveButton.IsEnabled = false;
        KeyStatus.Text = "Checking...";

        var lines = new List<string>();
        if (_api.HasKey) lines.AddRange(await CheckApiBibleAsync());
        if (_esv.HasKey)
        {
            string? problem = await _esv.CheckAsync();
            lines.Add(problem == null ? "ESV: key works" : "ESV: " + problem);
        }

        KeyStatus.Text = string.Join("   |   ", lines);
        SaveButton.IsEnabled = true;
    }

    private async Task<List<string>> CheckApiBibleAsync()
    {
        var lines = new List<string>();
        foreach (string version in ApiBibleSource.Versions)
        {
            try
            {
                string? id = await _api.FindBibleIdAsync(version);
                lines.Add(id != null ? $"{version}: found" : $"{version}: not on your plan");
            }
            catch (ApiBibleException ex)
            {
                lines.Add(ApiBibleSource.DescribeStatus(ex.Status, version));
                break;
            }
            catch (Exception)
            {
                lines.Add("Couldn't reach API.Bible. Check the internet connection.");
                break;
            }
        }
        return lines;
    }

    private void FillAbout()
    {
        var sb = new StringBuilder();
        sb.AppendLine("NKJV and NIV text is provided through API.Bible (American Bible Society) under its " +
                      "non-commercial license. ESV text is provided through Crossway's ESV API. " +
                      "All of it is used here free of charge, for church use. The King James Version is in the public domain.");
        sb.AppendLine();
        sb.AppendLine("Copyright notices, exactly as supplied with the text:");

        var notices = _cache.Notices;
        if (notices.Count == 0)
        {
            sb.AppendLine("(They appear here after you have loaded a passage. They are also shown on the " +
                          "projector under every passage.)");
        }
        foreach (var kv in notices)
        {
            sb.AppendLine();
            sb.AppendLine(kv.Key + ":");
            sb.AppendLine(kv.Value);
        }

        AboutText.Text = sb.ToString().TrimEnd();
    }
}
