using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;

namespace ChurchTimer;

public partial class ScriptureSettingsWindow : Window
{
    private readonly AppKeys _keys;
    private readonly ApiBibleSource _api;
    private readonly PassageCache _cache;

    public ScriptureSettingsWindow(AppKeys keys, ApiBibleSource api, PassageCache cache)
    {
        InitializeComponent();
        _keys = keys;
        _api = api;
        _cache = cache;

        KeyStatus.Text = _api.HasKey
            ? "A key is saved on this computer. Paste a new one only to replace it."
            : "No key saved yet.";
        FillAbout();
    }

    private async void SaveTest_Click(object sender, RoutedEventArgs e)
    {
        string typed = KeyBox.Password.Trim();
        if (typed.Length > 0)
        {
            _keys.ApiBibleKey = typed;
            _keys.BibleIds.Clear();       // look the Bibles up again with the new key
            _keys.Save();
            KeyBox.Clear();
        }

        if (!_api.HasKey)
        {
            KeyStatus.Text = "Paste your API.Bible key first.";
            return;
        }

        SaveButton.IsEnabled = false;
        KeyStatus.Text = "Checking with API.Bible...";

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

        KeyStatus.Text = string.Join("   |   ", lines);
        SaveButton.IsEnabled = true;
    }

    private void FillAbout()
    {
        var sb = new StringBuilder();
        sb.AppendLine("Scripture text is provided through API.Bible (American Bible Society) under its " +
                      "non-commercial license, for free use in church. The King James Version is in the public domain.");
        sb.AppendLine();
        sb.AppendLine("Copyright notices, exactly as supplied with the text:");

        var notices = _cache.Notices;
        if (notices.Count == 0)
        {
            sb.AppendLine("(They appear here after you have loaded a passage. They are also shown on the " +
                          "projector under every passage.)");
        }
        foreach (var kv in notices) sb.AppendLine($"{kv.Key}: {kv.Value}");

        AboutText.Text = sb.ToString().TrimEnd();
    }
}
