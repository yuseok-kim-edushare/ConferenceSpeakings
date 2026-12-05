using System.Text.RegularExpressions;

namespace Demo.Mcp.Read;

public sealed record DictionaryEntry(
    string Table,
    string Domain,
    string BizName,
    string[] Keywords,
    string Sensitivity,
    string Markdown);

public sealed record DictionaryDomain(string Domain, int TableCount, string Sample);

public sealed record DictionarySearchHit(
    string Table,
    string Domain,
    string BizName,
    string Snippet,
    int Score);

public sealed class DemoDictionaryService
{
    private const int SnippetLength = 400;
    private readonly Dictionary<string, DictionaryEntry> _tables;

    public DemoDictionaryService(string dictionaryRoot)
    {
        if (string.IsNullOrWhiteSpace(dictionaryRoot))
            throw new ArgumentException("A dictionary directory is required.", nameof(dictionaryRoot));
        if (!Directory.Exists(dictionaryRoot))
            throw new DirectoryNotFoundException($"Dictionary directory was not found: {dictionaryRoot}");

        var loaded = new Dictionary<string, DictionaryEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(dictionaryRoot, "*.md", SearchOption.AllDirectories))
        {
            var entry = Parse(File.ReadAllText(file));
            if (entry is null)
                throw new InvalidDataException($"Dictionary file does not match the five-line header: {file}");

            loaded[entry.Table] = entry;
        }

        if (loaded.Count == 0)
            throw new InvalidDataException($"Dictionary directory is empty: {dictionaryRoot}");

        _tables = loaded;
    }

    public static string ResolveRoot(string contentRoot)
    {
        var fromContent = Path.Combine(contentRoot, "dictionary");
        if (Directory.Exists(fromContent))
            return fromContent;

        var fromOutput = Path.Combine(AppContext.BaseDirectory, "dictionary");
        if (Directory.Exists(fromOutput))
            return fromOutput;

        throw new DirectoryNotFoundException($"Dictionary directory was not found under {contentRoot}.");
    }

    public IReadOnlyList<DictionaryDomain> ListDomains() =>
        _tables.Values
            .GroupBy(entry => entry.Domain)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new DictionaryDomain(
                group.Key,
                group.Count(),
                string.Join(", ", group.Take(3).Select(entry => entry.BizName))))
            .ToArray();

    public IReadOnlyList<DictionarySearchHit> Search(string query, int topN, string? domain = null)
    {
        if (topN < 1)
            topN = 1;
        if (topN > 20)
            topN = 20;

        var terms = Tokenize(query);
        return _tables.Values
            .Where(entry => domain is null || entry.Domain.Equals(domain, StringComparison.OrdinalIgnoreCase))
            .Select(entry => (Entry: entry, Score: Score(entry, terms)))
            .Where(hit => hit.Score > 0)
            .OrderByDescending(hit => hit.Score)
            .ThenBy(hit => hit.Entry.Table, StringComparer.OrdinalIgnoreCase)
            .Take(topN)
            .Select(hit => new DictionarySearchHit(
                hit.Entry.Table,
                hit.Entry.Domain,
                hit.Entry.BizName,
                Snippet(hit.Entry.Markdown),
                hit.Score))
            .ToArray();
    }

    public DictionaryEntry? Get(string table)
    {
        if (string.IsNullOrWhiteSpace(table))
            return null;

        var key = table.Trim();
        if (_tables.TryGetValue(key, out var entry))
            return entry;

        if (!key.Contains('.', StringComparison.Ordinal) && _tables.TryGetValue("dbo." + key, out entry))
            return entry;

        return null;
    }

    private static DictionaryEntry? Parse(string markdown)
    {
        var table = Regex.Match(markdown, @"^#\s+([\w]+\.[\w]+)", RegexOptions.Multiline).Groups[1].Value;
        if (string.IsNullOrEmpty(table))
            return null;

        return new DictionaryEntry(
            table,
            Header(markdown, "도메인") is { Length: > 0 } domain ? domain : "미분류",
            Header(markdown, "업무명"),
            Header(markdown, "키워드").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
            Header(markdown, "민감도") is { Length: > 0 } sensitivity ? sensitivity : "internal",
            markdown);
    }

    private static string Header(string markdown, string key) =>
        Regex.Match(markdown, $@"^{key}\s*[:：]\s*(.+)$", RegexOptions.Multiline).Groups[1].Value.Trim();

    private static string[] Tokenize(string query) =>
        Regex.Split(query.ToLowerInvariant(), @"[\s,;/·()\[\]]+")
            .Where(term => term.Length >= 2)
            .Distinct()
            .ToArray();

    private static int Score(DictionaryEntry entry, IReadOnlyList<string> terms)
    {
        var score = 0;
        var keywords = entry.Keywords
            .Select(keyword => keyword.ToLowerInvariant())
            .Where(keyword => keyword.Length >= 2)
            .ToArray();
        var name = (entry.BizName + " " + entry.Table).ToLowerInvariant();
        var nameTokens = Tokenize(name);
        var body = entry.Markdown.ToLowerInvariant();
        foreach (var term in terms)
        {
            if (keywords.Any(keyword => keyword.Contains(term, StringComparison.Ordinal) || term.Contains(keyword, StringComparison.Ordinal)))
                score += 10;
            if (name.Contains(term, StringComparison.Ordinal) || nameTokens.Any(token => term.Contains(token, StringComparison.Ordinal)))
                score += 6;
            if (body.Contains(term, StringComparison.Ordinal))
                score += 1;
        }

        return score;
    }

    private static string Snippet(string markdown) =>
        markdown.Length <= SnippetLength ? markdown : markdown[..SnippetLength] + " …";
}
