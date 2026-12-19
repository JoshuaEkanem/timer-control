using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace ChurchTimer;

// The ESV comes from Crossway's own service (api.esv.org), with its own key. Crossway's
// terms limit how much ESV text may be stored: at most 500 verses, and no more than half
// of any book. PassageCache.EnforceLimit applies that.
public class EsvSource
{
    public const int MaxStoredVerses = 500;

    public const string DefaultNotice =
        "ESV\u00AE Bible (The Holy Bible, English Standard Version\u00AE), copyright \u00A9 2001 by Crossway, " +
        "a publishing ministry of Good News Publishers. Used by permission. All rights reserved.";

    private const string Endpoint = "https://api.esv.org/v3/passage/text/";

    // Plain text, verse numbers as [16], no headings or footnotes, copyright notice at the end.
    private const string Options =
        "include-passage-references=false&include-verse-numbers=true&include-first-verse-numbers=true" +
        "&include-footnotes=false&include-footnote-body=false&include-headings=false" +
        "&include-short-copyright=false&include-copyright=true" +
        "&include-passage-horizontal-lines=false&line-length=0";

    // The notice follows the verses after a blank line and starts "ESV(R) Bible (The Holy Bible...".
    private static readonly Regex NoticeStart =
        new(@"\n\s*\n\s*(?=ESV\S*\s+Bible\s*\()", RegexOptions.Compiled);

    private readonly HttpClient _http;
    private readonly AppKeys _keys;

    public EsvSource(HttpClient http, AppKeys keys)
    {
        _http = http;
        _keys = keys;
    }

    public bool HasKey => !string.IsNullOrWhiteSpace(_keys.EsvKey);

    // "John 3:16-18", "John 3:16", "Psalm 23" (whole chapter), "Jude 1:3".
    public static string BuildQuery(BibleRef r, int chapterVerseCount)
    {
        string name = BibleBooks.DisplayName(r.Book);
        if (r.StartVerse == 0) return $"{name} {r.Chapter}";

        int start = r.StartVerse;
        int end = Math.Min(r.EndVerse ?? start, chapterVerseCount);
        return end <= start ? $"{name} {r.Chapter}:{start}" : $"{name} {r.Chapter}:{start}-{end}";
    }

    public static string BuildUrl(string query) =>
        $"{Endpoint}?q={Uri.EscapeDataString(query)}&{Options}";

    // Separates the verse text from the copyright notice that the service appends.
    // Notice = the first paragraph (shown on the projector); FullNotice = all of it (About page).
    public static (string Text, string Notice, string FullNotice) SplitNotice(string raw)
    {
        var m = NoticeStart.Match(raw);
        if (!m.Success) return (raw, DefaultNotice, DefaultNotice);

        string text = raw.Substring(0, m.Index);
        string tail = raw.Substring(m.Index + m.Length).Trim();

        var paragraphs = Regex.Split(tail, @"\n\s*\n")
            .Select(ApiBibleText.Clean)
            .Where(p => p.Length > 0)
            .ToList();

        if (paragraphs.Count == 0) return (text, DefaultNotice, DefaultNotice);
        return (text, paragraphs[0], string.Join("\n", paragraphs));
    }

    public static string DescribeStatus(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
            "The ESV service rejected the key. Open Keys & About and check it.",
        HttpStatusCode.NotFound or HttpStatusCode.BadRequest => "ESV doesn't have that passage.",
        HttpStatusCode.TooManyRequests => "The ESV usage limit has been reached for now. Try again later.",
        _ => $"The ESV service returned an error (code {(int)status})."
    };

    private async Task<(HttpStatusCode Status, string Body)> FetchAsync(string url)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Token", _keys.EsvKey.Trim());
        using var resp = await _http.SendAsync(req);
        byte[] bytes = await resp.Content.ReadAsByteArrayAsync();
        return (resp.StatusCode, Encoding.UTF8.GetString(bytes));
    }

    // Null when the key works, otherwise a message to show.
    public async Task<string?> CheckAsync()
    {
        if (!HasKey) return "No ESV key yet.";
        try
        {
            var (status, _) = await FetchAsync(BuildUrl("John 3:16"));
            return status == HttpStatusCode.OK ? null : DescribeStatus(status);
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException)
        {
            return "Couldn't reach the ESV service. Check the internet connection.";
        }
    }

    public async Task<(ScriptureResult? Result, string Error)> GetAsync(BibleRef r, int chapterVerseCount)
    {
        if (!HasKey)
            return (null, "No ESV key yet. Open Keys & About and paste your ESV key.");

        try
        {
            var (status, body) = await FetchAsync(BuildUrl(BuildQuery(r, chapterVerseCount)));
            if (status != HttpStatusCode.OK) return (null, DescribeStatus(status));
            return (ParseResponse(r, chapterVerseCount, body), "");
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException)
        {
            return (null, "Couldn't reach the ESV service. Check the internet connection " +
                          "(passages you prepared earlier still work).");
        }
        catch (Exception ex)
        {
            return (null, "Something went wrong reading the ESV text: " + ex.Message);
        }
    }

    private static ScriptureResult ParseResponse(BibleRef r, int chapterVerseCount, string body)
    {
        using var doc = JsonDocument.Parse(body);
        if (!doc.RootElement.TryGetProperty("passages", out var passages) ||
            passages.ValueKind != JsonValueKind.Array || passages.GetArrayLength() == 0)
            throw new InvalidDataException("The reply had no passage.");

        string raw = passages[0].GetString() ?? "";
        var (text, notice, fullNotice) = SplitNotice(raw);

        int expectedFirst = r.StartVerse == 0 ? 1 : r.StartVerse;
        var verses = ApiBibleText.ParseVerses(text, expectedFirst);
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
            VersionCode = "ESV",
            VersionName = "English Standard Version",
            Notice = notice,
            FullNotice = fullNotice,
            Book = r.Book,
            Chapter = r.Chapter,
            FirstVerse = whole ? 1 : first,
            LastVerse = last,
            ChapterVerseCount = chapterVerseCount,
            Verses = verses,
            FetchedUtc = DateTime.UtcNow
        };
    }
}
