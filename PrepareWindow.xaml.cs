using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace ChurchTimer;

public partial class PrepareWindow : Window
{
    private readonly BibleService _bible;
    private bool _busy;

    public PrepareWindow(BibleService bible)
    {
        InitializeComponent();
        _bible = bible;
    }

    private void Log(string line) => LogBox.AppendText(line + Environment.NewLine);

    private async void Download_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;

        var versions = new List<string>();
        if (NkjvBox.IsChecked == true) versions.Add("NKJV");
        if (NivBox.IsChecked == true) versions.Add("NIV");
        if (EsvBox.IsChecked == true) versions.Add("ESV");
        if (versions.Count == 0)
        {
            Log("Tick at least one version.");
            return;
        }

        var lines = RefsBox.Text
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        if (lines.Count == 0)
        {
            Log("Type at least one reference first.");
            return;
        }

        _busy = true;
        DownloadButton.IsEnabled = false;
        LogBox.Clear();

        int saved = 0, failed = 0, notKept = 0;
        foreach (string line in lines)
        {
            if (!ReferenceParser.TryParse(line, out var r, out var parseError) || r == null)
            {
                Log($"{line}: {parseError}");
                failed++;
                continue;
            }

            foreach (string version in versions)
            {
                var (result, error) = await _bible.GetAsync(version, r);
                if (result == null)
                {
                    Log($"FAILED  {line} ({version}): {error}");
                    failed++;
                }
                else if (_bible.IsSaved(version, r))
                {
                    Log($"OK      {result.Reference} ({version})");
                    saved++;
                }
                else
                {
                    // ESV only allows a small amount of text to be kept on the computer.
                    Log($"LIVE    {result.Reference} ({version}): shown fine, but not kept for offline use " +
                        "(ESV allows at most 500 verses, and no more than half of a book)");
                    notKept++;
                }
            }
        }

        Log("");
        Log($"Done. {saved} saved for offline use, {notKept} not kept, {failed} failed.");
        if (saved > 0)
            Log("Saved passages work without internet. Prepare them again within 14 days to keep them current.");

        DownloadButton.IsEnabled = true;
        _busy = false;
    }
}
