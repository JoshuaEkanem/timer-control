using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace ChurchTimer;

public record VerseText(int Number, string Text);

// StartVerse = 0 means "the whole chapter". EndVerse = null means a single verse.
public record BibleRef(int Book, int Chapter, int StartVerse, int? EndVerse);

public class ScriptureResult
{
    public string Reference { get; init; } = "";
    public string VersionCode { get; init; } = "";
    public string VersionName { get; init; } = "";
    public string Notice { get; init; } = "";
    public string FullNotice { get; init; } = "";      // longer notice for the About page, when there is one
    public int Book { get; init; }
    public int Chapter { get; init; }
    public int FirstVerse { get; init; }
    public int LastVerse { get; init; }
    public int ChapterVerseCount { get; init; }
    public List<VerseText> Verses { get; init; } = new();

    // Set for text that came from API.Bible: the token to report back when it is displayed.
    public string FumsToken { get; init; } = "";
    public DateTime FetchedUtc { get; init; }
}

public static class BibleBooks
{
    public static readonly string[] Names =
    {
        "Genesis", "Exodus", "Leviticus", "Numbers", "Deuteronomy", "Joshua", "Judges", "Ruth",
        "1 Samuel", "2 Samuel", "1 Kings", "2 Kings", "1 Chronicles", "2 Chronicles", "Ezra",
        "Nehemiah", "Esther", "Job", "Psalms", "Proverbs", "Ecclesiastes", "Song of Solomon",
        "Isaiah", "Jeremiah", "Lamentations", "Ezekiel", "Daniel", "Hosea", "Joel", "Amos",
        "Obadiah", "Jonah", "Micah", "Nahum", "Habakkuk", "Zephaniah", "Haggai", "Zechariah",
        "Malachi", "Matthew", "Mark", "Luke", "John", "Acts", "Romans", "1 Corinthians",
        "2 Corinthians", "Galatians", "Ephesians", "Philippians", "Colossians",
        "1 Thessalonians", "2 Thessalonians", "1 Timothy", "2 Timothy", "Titus", "Philemon",
        "Hebrews", "James", "1 Peter", "2 Peter", "1 John", "2 John", "3 John", "Jude", "Revelation"
    };

    // Short forms people type, in the same order as Names (lower case, no spaces or dots).
    private static readonly string[][] Abbrevs =
    {
        new[] { "gen", "ge", "gn" },
        new[] { "exod", "exo", "ex" },
        new[] { "lev", "le", "lv" },
        new[] { "num", "nu", "nm", "nb" },
        new[] { "deut", "de", "dt" },
        new[] { "josh", "jos", "jsh" },
        new[] { "judg", "jdg", "jg" },
        new[] { "ru", "rth" },
        new[] { "1sam", "1sa", "1sm" },
        new[] { "2sam", "2sa", "2sm" },
        new[] { "1kgs", "1ki", "1k" },
        new[] { "2kgs", "2ki", "2k" },
        new[] { "1chr", "1ch" },
        new[] { "2chr", "2ch" },
        new[] { "ezr" },
        new[] { "neh", "ne" },
        new[] { "esth", "est" },
        new[] { "jb" },
        new[] { "ps", "psa", "psalm", "pslm", "psm", "pss" },
        new[] { "prov", "pro", "prv", "pr" },
        new[] { "eccl", "ecc", "ecl", "qoh" },
        new[] { "song", "sos", "songofsongs", "sg", "cant" },
        new[] { "isa", "is" },
        new[] { "jer", "je" },
        new[] { "lam", "la" },
        new[] { "ezek", "eze", "ezk" },
        new[] { "dan", "da", "dn" },
        new[] { "hos", "ho" },
        new[] { "joe", "jl" },
        new[] { "am" },
        new[] { "obad", "ob" },
        new[] { "jon", "jnh" },
        new[] { "mic", "mc" },
        new[] { "nah", "na" },
        new[] { "hab", "hb" },
        new[] { "zeph", "zep", "zp" },
        new[] { "hag", "hg" },
        new[] { "zech", "zec", "zc" },
        new[] { "mal", "ml" },
        new[] { "matt", "mat", "mt" },
        new[] { "mrk", "mar", "mk", "mr" },
        new[] { "luk", "lk" },
        new[] { "joh", "jhn", "jn" },
        new[] { "act", "ac" },
        new[] { "rom", "ro", "rm" },
        new[] { "1cor", "1co" },
        new[] { "2cor", "2co" },
        new[] { "gal", "ga" },
        new[] { "eph", "ep" },
        new[] { "phil", "php", "pp" },
        new[] { "col" },
        new[] { "1thess", "1thes", "1th" },
        new[] { "2thess", "2thes", "2th" },
        new[] { "1tim", "1ti" },
        new[] { "2tim", "2ti" },
        new[] { "tit", "ti" },
        new[] { "philem", "phm", "pm" },
        new[] { "heb" },
        new[] { "jas", "jm" },
        new[] { "1pet", "1pe", "1pt", "1p" },
        new[] { "2pet", "2pe", "2pt", "2p" },
        new[] { "1jn", "1jo", "1j" },
        new[] { "2jn", "2jo", "2j" },
        new[] { "3jn", "3jo", "3j" },
        new[] { "jud", "jd" },
        new[] { "rev", "re", "rv", "revelations" }
    };

    private static readonly HashSet<int> SingleChapterBooks = new() { 30, 56, 62, 63, 64 };

    private static readonly Dictionary<string, int> Aliases = BuildAliases();

    private static Dictionary<string, int> BuildAliases()
    {
        var map = new Dictionary<string, int>();
        for (int i = 0; i < Names.Length; i++)
        {
            map[Normalize(Names[i])] = i;
            foreach (var a in Abbrevs[i]) map.TryAdd(a, i);
        }
        return map;
    }

    public static string Normalize(string s) =>
        s.ToLowerInvariant().Replace(".", "").Replace(" ", "");

    public static bool IsSingleChapter(int book) => SingleChapterBooks.Contains(book);

    public static string DisplayName(int book) => book == 18 ? "Psalm" : Names[book];

    // Returns the book index, or -1 when the text matches no book (or more than one).
    public static int Find(string key)
    {
        if (string.IsNullOrEmpty(key)) return -1;
        if (Aliases.TryGetValue(key, out int exact)) return exact;

        var hits = Aliases
            .Where(kv => kv.Key.StartsWith(key, StringComparison.Ordinal))
            .Select(kv => kv.Value)
            .Distinct()
            .ToList();
        return hits.Count == 1 ? hits[0] : -1;
    }
}

public static class ReferenceParser
{
    private static readonly Regex Pattern = new(
        @"^\s*(?:(?<num>[1-3])\s*)?(?<book>[A-Za-z][A-Za-z\.\s]*?)\s*(?<ch>\d{1,3})(?:\s*[:\.\s]\s*(?<v1>\d{1,3}))?(?:\s*[-\u2013\u2014]\s*(?<v2>\d{1,3}))?\s*$",
        RegexOptions.Compiled);

    public static bool TryParse(string? input, out BibleRef? result, out string error)
    {
        result = null;
        error = "";

        var m = Pattern.Match(input ?? "");
        if (!m.Success)
        {
            error = "Type a reference like John 3:16 or 1 Cor 13:4-7.";
            return false;
        }

        string key = BibleBooks.Normalize(m.Groups["num"].Value + m.Groups["book"].Value);
        int book = BibleBooks.Find(key);
        if (book < 0)
        {
            string typed = (m.Groups["num"].Value + " " + m.Groups["book"].Value).Trim();
            error = $"I don't recognise the book \"{typed}\".";
            return false;
        }

        int ch = int.Parse(m.Groups["ch"].Value);
        bool hasV1 = m.Groups["v1"].Success;
        bool hasV2 = m.Groups["v2"].Success;
        int v1 = hasV1 ? int.Parse(m.Groups["v1"].Value) : 0;
        int v2 = hasV2 ? int.Parse(m.Groups["v2"].Value) : 0;

        if (ch < 1 || (hasV1 && v1 < 1) || (hasV2 && v2 < 1))
        {
            error = "Chapter and verse numbers start at 1.";
            return false;
        }

        // Books with one chapter: "Jude 5" and "Jude 3-5" mean verses, not chapters.
        if (BibleBooks.IsSingleChapter(book) && !hasV1)
        {
            result = new BibleRef(book, 1, ch, hasV2 ? v2 : null);
            return true;
        }

        if (!hasV1 && hasV2)
        {
            error = "Chapter ranges aren't supported. Try one chapter (John 3) or verses (John 3:16-18).";
            return false;
        }

        result = hasV1
            ? new BibleRef(book, ch, v1, hasV2 ? v2 : null)
            : new BibleRef(book, ch, 0, null);
        return true;
    }

    // The passage just after (direction > 0) or just before (direction < 0) the one given,
    // the same length, within the same chapter. Null when there is nothing further.
    public static BibleRef? Shift(ScriptureResult r, int direction)
    {
        int len = r.LastVerse - r.FirstVerse + 1;
        int start, end;
        if (direction > 0)
        {
            start = r.LastVerse + 1;
            end = start + len - 1;
        }
        else
        {
            end = r.FirstVerse - 1;
            if (end < 1) return null;
            start = Math.Max(1, end - len + 1);
        }

        if (start > r.ChapterVerseCount) return null;
        end = Math.Min(end, r.ChapterVerseCount);
        return new BibleRef(r.Book, r.Chapter, start, end > start ? end : null);
    }
}

// Long passages are split into screens so the text stays big enough to read from the back
// of the room. Each screen holds whole verses, up to a budget of characters.
public static class ScripturePaging
{
    // From "biggest text" (few verses per screen) to "most text per screen".
    public static readonly int[] CharBudgets = { 240, 330, 440, 600, 800 };
    public const int DefaultLevel = 1;

    public static List<List<VerseText>> Paginate(IReadOnlyList<VerseText> verses, int budget)
    {
        var pages = new List<List<VerseText>>();
        var current = new List<VerseText>();
        int size = 0;

        foreach (var v in verses)
        {
            int len = v.Text.Length + 4;                      // 4 = the verse number and a space
            if (current.Count > 0 && size + len > budget)
            {
                pages.Add(current);
                current = new List<VerseText>();
                size = 0;
            }
            current.Add(v);
            size += len;
        }

        if (current.Count > 0) pages.Add(current);
        if (pages.Count == 0) pages.Add(new List<VerseText>());
        return pages;
    }

    // "Romans 8:1-11" for one screen of a longer passage; the full reference otherwise.
    public static string PageReference(ScriptureResult r, IReadOnlyList<VerseText> page, bool multiplePages)
    {
        if (!multiplePages || page.Count == 0) return r.Reference;

        string name = BibleBooks.DisplayName(r.Book);
        int first = page[0].Number;
        int last = page[^1].Number;
        return first == last
            ? $"{name} {r.Chapter}:{first}"
            : $"{name} {r.Chapter}:{first}\u2013{last}";
    }

    // The screen that contains this verse (used when the text size changes mid-passage).
    public static int PageContaining(List<List<VerseText>> pages, int verseNumber)
    {
        for (int i = 0; i < pages.Count; i++)
            if (pages[i].Any(v => v.Number >= verseNumber)) return i;
        return Math.Max(0, pages.Count - 1);
    }
}

public class KjvBookData
{
    public string Name { get; set; } = "";
    public List<List<string>> Chapters { get; set; } = new();
}

// The King James Version is public domain, so it ships inside the app and works offline.
public class KjvSource
{
    private readonly Lazy<List<KjvBookData>> _books = new(Load);

    private static List<KjvBookData> Load()
    {
        var asm = Assembly.GetExecutingAssembly();
        using var stream = asm.GetManifestResourceStream("kjv.json")
            ?? throw new InvalidOperationException("The KJV data file (kjv.json) is missing from the app.");
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        return JsonSerializer.Deserialize<List<KjvBookData>>(stream, options) ?? new();
    }

    // Verses in a whole book (used for publishers' "no more than half a book" rules).
    public int BookVerseCount(int book)
    {
        try
        {
            var books = _books.Value;
            return book >= 0 && book < books.Count ? books[book].Chapters.Sum(c => c.Count) : 0;
        }
        catch
        {
            return 0;
        }
    }

    public ScriptureResult? Get(BibleRef r, out string error)
    {
        error = "";
        List<KjvBookData> books;
        try
        {
            books = _books.Value;
        }
        catch (Exception ex)
        {
            error = "Could not load the KJV text: " + ex.Message;
            return null;
        }

        if (r.Book < 0 || r.Book >= books.Count)
        {
            error = "Book not found.";
            return null;
        }

        var book = books[r.Book];
        string name = BibleBooks.DisplayName(r.Book);

        if (r.Chapter < 1 || r.Chapter > book.Chapters.Count)
        {
            error = book.Chapters.Count == 1
                ? $"{book.Name} has only 1 chapter."
                : $"{book.Name} has {book.Chapters.Count} chapters.";
            return null;
        }

        var verses = book.Chapters[r.Chapter - 1];
        bool whole = r.StartVerse == 0;
        int start = whole ? 1 : r.StartVerse;
        int end = whole ? verses.Count : (r.EndVerse ?? r.StartVerse);

        if (start > verses.Count)
        {
            error = $"{name} {r.Chapter} has {verses.Count} verses.";
            return null;
        }

        if (end < start) end = start;
        end = Math.Min(end, verses.Count);

        string reference;
        if (whole) reference = $"{name} {r.Chapter}";
        else if (end == start) reference = $"{name} {r.Chapter}:{start}";
        else reference = $"{name} {r.Chapter}:{start}\u2013{end}";

        var list = new List<VerseText>();
        for (int v = start; v <= end; v++) list.Add(new VerseText(v, verses[v - 1]));

        return new ScriptureResult
        {
            Reference = reference,
            VersionCode = "KJV",
            VersionName = "King James Version",
            Notice = "King James Version (public domain)",
            Book = r.Book,
            Chapter = r.Chapter,
            FirstVerse = start,
            LastVerse = end,
            ChapterVerseCount = verses.Count,
            Verses = list
        };
    }
}

// One place to ask for a passage in any version. The KJV is built in and works offline.
// NKJV and NIV come from API.Bible and the ESV from Crossway; all three are saved on this
// computer, so passages looked up or prepared earlier work without internet.
public class BibleService
{
    public static readonly string[] Versions = { "KJV", "NKJV", "NIV", "ESV" };

    private readonly KjvSource _kjv = new();
    private readonly ApiBibleSource _api;
    private readonly EsvSource _esv;
    private readonly PassageCache _cache;

    public BibleService(ApiBibleSource api, EsvSource esv, PassageCache cache)
    {
        _api = api;
        _esv = esv;
        _cache = cache;
    }

    // True when this passage is kept on the computer (ESV keeps only a small amount).
    public bool IsSaved(string version, BibleRef r) =>
        _cache.TryGet(PassageCache.Key(version, r)) != null;

    public async Task<(ScriptureResult? Result, string Error)> GetAsync(string version, BibleRef r)
    {
        // Every version is checked against the KJV's chapters and verses first, so typos
        // such as "John 99" are caught without using the internet.
        var kjv = _kjv.Get(r, out var kjvError);
        if (kjv == null) return (null, kjvError);
        if (version == "KJV") return (kjv, "");

        bool isEsv = version == "ESV";
        if (!isEsv && !ApiBibleSource.Handles(version))
            return (null, $"{version} isn't available.");

        string key = PassageCache.Key(version, r);
        var cached = _cache.TryGet(key);
        if (cached != null && cached.Age < PassageCache.RefreshAfter) return (cached.Result, "");

        var (live, error) = isEsv
            ? await _esv.GetAsync(r, kjv.ChapterVerseCount)
            : await _api.GetAsync(version, r, kjv.ChapterVerseCount);

        if (live != null)
        {
            _cache.Put(key, live);
            if (isEsv) _cache.EnforceLimit("ESV", EsvSource.MaxStoredVerses, _kjv.BookVerseCount);
            return (live, "");
        }

        // No connection (or a problem): an older saved copy is still fine for up to 30 days.
        if (cached != null) return (cached.Result, "");
        return (null, error);
    }
}
