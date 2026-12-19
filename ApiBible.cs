using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace ChurchTimer;

public static class AppPaths
{
    public static string Folder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ChurchTimer");

    public static string Combine(string name) => Path.Combine(Folder, name);
}

// Keys live in %AppData%\ChurchTimer\keys.json, outside the project, so they are never
// committed to Git.
public class AppKeys
{
    public string ApiBibleKey { get; set; } = "";
    public string EsvKey { get; set; } = "";
    public Dictionary<string, string> BibleIds { get; set; } = new();
    public string DeviceId { get; set; } = "";

    public static AppKeys Load()
    {
        AppKeys keys = new();
        try
        {
            string path = AppPaths.Combine("keys.json");
            if (File.Exists(path))
                keys = JsonSerializer.Deserialize<AppKeys>(File.ReadAllText(path)) ?? new();
        }
        catch { }

        if (string.IsNullOrWhiteSpace(keys.DeviceId))
        {
            keys.DeviceId = Guid.NewGuid().ToString("N");   // anonymous, random
            keys.Save();
        }
        return keys;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Folder);
            File.WriteAllText(AppPaths.Combine("keys.json"),
                JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}

public class CacheEntry
{
    public DateTime FetchedUtc { get; set; }
    public ScriptureResult Result { get; set; } = new();

    [JsonIgnore]
    public TimeSpan Age => DateTime.UtcNow - FetchedUtc;
}

public class CacheFile
{
    public Dictionary<string, CacheEntry> Entries { get; set; } = new();
    public Dictionary<string, string> Notices { get; set; } = new();
}

// Passages downloaded from API.Bible are kept on this computer so they work offline.
// Rules from API.Bible: keep it small, and refresh within 30 days. Entries younger than
// 14 days are served without asking the internet; older ones are refreshed when a
// connection is available, and dropped for good after 30 days.
public class PassageCache
{
    public static readonly TimeSpan RefreshAfter = TimeSpan.FromDays(14);
    public static readonly TimeSpan HardLimit = TimeSpan.FromDays(30);
    private const int MaxEntries = 400;

    private readonly object _lock = new();
    private CacheFile _data = new();

    public PassageCache()
    {
        try
        {
            string path = AppPaths.Combine("passages.json");
            if (File.Exists(path))
                _data = JsonSerializer.Deserialize<CacheFile>(File.ReadAllText(path)) ?? new();
        }
        catch
        {
            _data = new();
        }
    }

    public static string Key(string version, BibleRef r) =>
        $"{version}|{r.Book}|{r.Chapter}|{r.StartVerse}|{r.EndVerse}";

    public int Count
    {
        get { lock (_lock) return _data.Entries.Count; }
    }

    // Copyright lines exactly as supplied with the text, per version.
    public Dictionary<string, string> Notices
    {
        get { lock (_lock) return new Dictionary<string, string>(_data.Notices); }
    }

    public CacheEntry? TryGet(string key)
    {
        lock (_lock)
        {
            if (!_data.Entries.TryGetValue(key, out var entry)) return null;
            if (entry.Age >= HardLimit)
            {
                _data.Entries.Remove(key);
                Save();
                return null;
            }
            return entry;
        }
    }

    public void Put(string key, ScriptureResult result)
    {
        lock (_lock)
        {
            _data.Entries[key] = new CacheEntry { FetchedUtc = DateTime.UtcNow, Result = result };
            string notice = !string.IsNullOrWhiteSpace(result.FullNotice) ? result.FullNotice : result.Notice;
            if (!string.IsNullOrWhiteSpace(notice))
                _data.Notices[result.VersionCode] = notice;

            while (_data.Entries.Count > MaxEntries)
            {
                string oldest = _data.Entries.OrderBy(kv => kv.Value.FetchedUtc).First().Key;
                _data.Entries.Remove(oldest);
            }
            Save();
        }
    }

    // Some publishers limit how much text may be kept. Keeps the newest saved passages of this
    // version within: maxTotalVerses overall, and no more than half of any one book.
    public void EnforceLimit(string version, int maxTotalVerses, Func<int, int> bookVerseCount)
    {
        lock (_lock)
        {
            string prefix = version + "|";
            var mine = _data.Entries
                .Where(kv => kv.Key.StartsWith(prefix, StringComparison.Ordinal))
                .OrderByDescending(kv => kv.Value.FetchedUtc)
                .ToList();

            int total = 0;
            var perBook = new Dictionary<int, int>();
            bool changed = false;

            foreach (var kv in mine)
            {
                int n = kv.Value.Result.Verses.Count;
                int book = kv.Value.Result.Book;
                int bookTotal = perBook.GetValueOrDefault(book);
                int halfBook = bookVerseCount(book) / 2;

                if (total + n > maxTotalVerses || bookTotal + n > halfBook)
                {
                    _data.Entries.Remove(kv.Key);
                    changed = true;
                    continue;
                }

                total += n;
                perBook[book] = bookTotal + n;
            }

            if (changed) Save();
        }
    }

    // How many verses of this version are currently saved.
    public int SavedVerses(string version)
    {
        lock (_lock)
        {
            string prefix = version + "|";
            return _data.Entries
                .Where(kv => kv.Key.StartsWith(prefix, StringComparison.Ordinal))
                .Sum(kv => kv.Value.Result.Verses.Count);
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Folder);
            File.WriteAllText(AppPaths.Combine("passages.json"), JsonSerializer.Serialize(_data));
        }
        catch { }
    }
}

public static class ApiBibleText
{
    // The text arrives like "  [16] For God so loved ... life.  [17] For God did not ..."
    private static readonly Regex Marker = new(@"\[(\d{1,3})[^\]]*\]", RegexOptions.Compiled);

    public static string Clean(string s) =>
        Regex.Replace(s.Replace("\u00B6", " "), @"\s+", " ").Trim();

    public static List<VerseText> ParseVerses(string content, int expectedFirstVerse)
    {
        var list = new List<VerseText>();
        if (string.IsNullOrWhiteSpace(content)) return list;

        var matches = Marker.Matches(content);
        if (matches.Count == 0)
        {
            // No verse markers at all: treat the whole text as the first verse.
            string whole = Clean(content);
            if (whole.Length > 0) list.Add(new VerseText(expectedFirstVerse, whole));
            return list;
        }

        for (int i = 0; i < matches.Count; i++)
        {
            int start = matches[i].Index + matches[i].Length;
            int end = i + 1 < matches.Count ? matches[i + 1].Index : content.Length;
            string text = Clean(content.Substring(start, end - start));
            if (text.Length == 0) continue;    // a verse some editions leave out
            list.Add(new VerseText(int.Parse(matches[i].Groups[1].Value), text));
        }
        return list;
    }

    public static string CleanNotice(string raw)
    {
        string noTags = Regex.Replace(raw ?? "", "<[^>]+>", " ");
        return Clean(WebUtility.HtmlDecode(noTags));
    }
}

public class ApiBibleException : Exception
{
    public HttpStatusCode Status { get; }

    public ApiBibleException(HttpStatusCode status) : base("API.Bible returned " + (int)status)
    {
        Status = status;
    }
}

public class ApiBibleSource
{
    private const string BaseUrl = "https://rest.api.bible/v1";
    private const string Options =
        "content-type=text&include-titles=false&include-notes=false&include-verse-numbers=true&include-chapter-numbers=false&include-verse-spans=false";

    public static readonly string[] Versions = { "NKJV", "NIV" };

    // Standard three-letter book codes, in the same order as BibleBooks.Names.
    private static readonly string[] Usfm =
    {
        "GEN", "EXO", "LEV", "NUM", "DEU", "JOS", "JDG", "RUT", "1SA", "2SA", "1KI", "2KI", "1CH", "2CH",
        "EZR", "NEH", "EST", "JOB", "PSA", "PRO", "ECC", "SNG", "ISA", "JER", "LAM", "EZK", "DAN", "HOS",
        "JOL", "AMO", "OBA", "JON", "MIC", "NAM", "HAB", "ZEP", "HAG", "ZEC", "MAL", "MAT", "MRK", "LUK",
        "JHN", "ACT", "ROM", "1CO", "2CO", "GAL", "EPH", "PHP", "COL", "1TH", "2TH", "1TI", "2TI", "TIT",
        "PHM", "HEB", "JAS", "1PE", "2PE", "1JN", "2JN", "3JN", "JUD", "REV"
    };

    private readonly HttpClient _http;
    private readonly AppKeys _keys;

    public ApiBibleSource(HttpClient http, AppKeys keys)
    {
        _http = http;
        _keys = keys;
    }

    public bool HasKey => !string.IsNullOrWhiteSpace(_keys.ApiBibleKey);

    public static bool Handles(string version) => Versions.Contains(version);

    public static string VersionName(string version) =>
        version == "NKJV" ? "New King James Version" : "New International Version";

    private static string[] Candidates(string version) =>
        version == "NKJV" ? new[] { "NKJV" } : new[] { "NIV11", "NIV" };

    public static string DescribeStatus(HttpStatusCode status, string version) => status switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
            "API.Bible rejected the key. Open Keys & About and check it.",
        HttpStatusCode.NotFound => $"{version} doesn't have that passage.",
        HttpStatusCode.TooManyRequests =>
            "API.Bible's usage limit has been reached for now. Try again later.",
        _ => $"API.Bible returned an error (code {(int)status})."
    };

    private async Task<(HttpStatusCode Status, string Body)> GetAsync(string url)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Add("api-key", _keys.ApiBibleKey.Trim());
        using var resp = await _http.SendAsync(req);
        byte[] bytes = await resp.Content.ReadAsByteArrayAsync();
        return (resp.StatusCode, Encoding.UTF8.GetString(bytes));
    }

    // Finds this version's ID among the Bibles on the account (and remembers it).
    public async Task<string?> FindBibleIdAsync(string version)
    {
        if (_keys.BibleIds.TryGetValue(version, out var known) && !string.IsNullOrWhiteSpace(known))
            return known;

        var (status, body) = await GetAsync(BaseUrl + "/bibles");
        if (status != HttpStatusCode.OK) throw new ApiBibleException(status);

        using var doc = JsonDocument.Parse(body);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            return null;

        foreach (bool englishOnly in new[] { true, false })
        {
            foreach (string abbr in Candidates(version))
            {
                foreach (var b in data.EnumerateArray())
                {
                    string a = Text(b, "abbreviation");
                    string al = Text(b, "abbreviationLocal");
                    if (!string.Equals(a, abbr, StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(al, abbr, StringComparison.OrdinalIgnoreCase)) continue;

                    if (englishOnly && !IsEnglish(b)) continue;

                    string id = Text(b, "id");
                    if (id.Length == 0) continue;

                    _keys.BibleIds[version] = id;
                    _keys.Save();
                    return id;
                }
            }
        }
        return null;
    }

    private static string Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";

    private static bool IsEnglish(JsonElement bible) =>
        bible.TryGetProperty("language", out var lang) && Text(lang, "id") == "eng";

    public static List<string> BuildUrls(string bibleId, BibleRef r, int chapterVerseCount)
    {
        string chapter = $"{Usfm[r.Book]}.{r.Chapter}";
        string root = $"{BaseUrl}/bibles/{bibleId}";
        var urls = new List<string>();

        if (r.StartVerse == 0)
        {
            urls.Add($"{root}/chapters/{chapter}?{Options}");
            urls.Add($"{root}/passages/{chapter}.1-{chapter}.{chapterVerseCount}?{Options}");
        }
        else
        {
            int start = r.StartVerse;
            int end = Math.Min(r.EndVerse ?? start, chapterVerseCount);
            if (end <= start)
            {
                urls.Add($"{root}/verses/{chapter}.{start}?{Options}");
                urls.Add($"{root}/passages/{chapter}.{start}-{chapter}.{start}?{Options}");
            }
            else
            {
                urls.Add($"{root}/passages/{chapter}.{start}-{chapter}.{end}?{Options}");
            }
        }
        return urls;
    }

    public async Task<(ScriptureResult? Result, string Error)> GetAsync(
        string version, BibleRef r, int chapterVerseCount)
    {
        if (!HasKey)
            return (null, "No API.Bible key yet. Open Keys & About and paste your key.");

        try
        {
            string? bibleId = await FindBibleIdAsync(version);
            if (bibleId == null)
            {
                return (null, $"{version} isn't on your API.Bible plan. Add it in your dashboard " +
                              "(Plan, then Edit Plan, then Edit Bible Licenses).");
            }

            HttpStatusCode last = HttpStatusCode.NotFound;
            foreach (string url in BuildUrls(bibleId, r, chapterVerseCount))
            {
                var (status, body) = await GetAsync(url);
                if (status == HttpStatusCode.OK)
                    return (ParseResponse(version, r, chapterVerseCount, body), "");

                last = status;
                if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                    or HttpStatusCode.TooManyRequests) break;
            }
            return (null, DescribeStatus(last, version));
        }
        catch (ApiBibleException ex)
        {
            return (null, DescribeStatus(ex.Status, version));
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException)
        {
            return (null, "Couldn't reach API.Bible. Check the internet connection " +
                          "(passages you prepared earlier still work).");
        }
        catch (Exception ex)
        {
            return (null, $"Something went wrong reading the {version} text: {ex.Message}");
        }
    }

    private static ScriptureResult ParseResponse(string version, BibleRef r, int chapterVerseCount, string body)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var data = root.GetProperty("data");

        string content = Text(data, "content");
        string copyright = ApiBibleText.CleanNotice(Text(data, "copyright"));
        string fums = root.TryGetProperty("meta", out var meta) ? Text(meta, "fumsToken") : "";

        int expectedFirst = r.StartVerse == 0 ? 1 : r.StartVerse;
        var verses = ApiBibleText.ParseVerses(content, expectedFirst);
        if (verses.Count == 0) throw new InvalidDataException("The reply had no verse text.");

        int first = verses[0].Number;
        int last = verses[^1].Number;
        string name = BibleBooks.DisplayName(r.Book);
        bool whole = r.StartVerse == 0;

        string reference = whole ? $"{name} {r.Chapter}"
            : first == last ? $"{name} {r.Chapter}:{first}"
            : $"{name} {r.Chapter}:{first}\u2013{last}";

        return new ScriptureResult
        {
            Reference = reference,
            VersionCode = version,
            VersionName = VersionName(version),
            Notice = copyright,
            Book = r.Book,
            Chapter = r.Chapter,
            FirstVerse = whole ? 1 : first,
            LastVerse = last,
            ChapterVerseCount = chapterVerseCount,
            Verses = verses,
            FumsToken = fums,
            FetchedUtc = DateTime.UtcNow
        };
    }
}

// API.Bible asks apps to report each time a passage is displayed (anonymously). Reports
// are queued on disk and sent when there is a connection, so offline use is not a problem.
public class FumsReporter
{
    private const int MaxQueue = 500;
    private const int BatchSize = 5;

    private readonly HttpClient _http;
    private readonly string _deviceId;
    private readonly string _sessionId = Guid.NewGuid().ToString("N");
    private readonly string _queuePath;
    private readonly List<string> _queue = new();
    private bool _flushing;

    public FumsReporter(HttpClient http, string deviceId, string queuePath)
    {
        _http = http;
        _deviceId = deviceId;
        _queuePath = queuePath;
        try
        {
            if (File.Exists(queuePath))
                _queue.AddRange(JsonSerializer.Deserialize<List<string>>(File.ReadAllText(queuePath)) ?? new());
        }
        catch { }
    }

    public int Pending
    {
        get { lock (_queue) return _queue.Count; }
    }

    public string BuildUrl(IEnumerable<string> tokens) =>
        "https://fums.api.bible/f3?" +
        string.Join("&", tokens.Select(t => "t=" + Uri.EscapeDataString(t))) +
        "&dId=" + Uri.EscapeDataString(_deviceId) +
        "&sId=" + Uri.EscapeDataString(_sessionId);

    public void Report(string token)
    {
        if (string.IsNullOrWhiteSpace(token)) return;
        lock (_queue)
        {
            _queue.Add(token);
            while (_queue.Count > MaxQueue) _queue.RemoveAt(0);
            Save();
        }
        _ = FlushAsync();
    }

    public async Task FlushAsync()
    {
        if (_flushing) return;
        _flushing = true;
        try
        {
            while (true)
            {
                List<string> batch;
                lock (_queue) batch = _queue.Take(BatchSize).ToList();
                if (batch.Count == 0) break;

                using var resp = await _http.GetAsync(BuildUrl(batch));
                if (!resp.IsSuccessStatusCode) break;     // try again later

                lock (_queue)
                {
                    _queue.RemoveRange(0, Math.Min(batch.Count, _queue.Count));
                    Save();
                }
            }
        }
        catch
        {
            // offline: the reports stay queued
        }
        finally
        {
            _flushing = false;
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_queuePath)!);
            File.WriteAllText(_queuePath, JsonSerializer.Serialize(_queue));
        }
        catch { }
    }
}
