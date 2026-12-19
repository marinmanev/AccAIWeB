using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace AccAI.Data.Ai.Knowledge;

/// <summary>One logical part of the program's help: a "## " section of a Markdown file.</summary>
public sealed record KnowledgeChunk(string Id, string File, string Topic, string Section, string Text, IReadOnlyList<string> Screens);

public sealed record KnowledgeHit(KnowledgeChunk Chunk, double Score);

/// <summary>
/// The assistant's knowledge of AccAIWeB itself: the Markdown help in docs/assistant-knowledge, split into sections and
/// searched locally with BM25 (no embeddings, nothing leaves the server). The help is built into the program; a server
/// can point <c>Assistant:KnowledgePath</c> at a folder instead, and the index is rebuilt when a file there changes.
/// </summary>
public sealed partial class AccAIKnowledgeBase
{
    private const string ResourcePrefix = "AccAI.Knowledge.";
    private const int MaxChunkChars = 1600;
    private static readonly TimeSpan RecheckEvery = TimeSpan.FromSeconds(10);

    private readonly string? _folder;
    private readonly object _lock = new();
    private Index _index;
    private string _folderStamp = "";
    private DateTime _checkedAt;

    private AccAIKnowledgeBase(string? folder, IEnumerable<(string File, string Text)> files)
    {
        _folder = folder;
        _index = Index.Build(files);
    }

    /// <summary>The help that is built into the program.</summary>
    public static AccAIKnowledgeBase Embedded() => new(null, EmbeddedFiles());

    /// <summary>The help in a folder, re-read when a file changes. Falls back to the built-in help when the folder has none.</summary>
    public static AccAIKnowledgeBase FromFolder(string folder)
    {
        var kb = new AccAIKnowledgeBase(folder, []);
        kb.RefreshIfChanged(force: true);
        return kb;
    }

    /// <summary>For tests.</summary>
    public static AccAIKnowledgeBase FromTexts(IEnumerable<(string File, string Text)> files) => new(null, files);

    public IReadOnlyList<KnowledgeChunk> Chunks { get { RefreshIfChanged(); return _index.Chunks; } }

    /// <summary>Changes whenever the indexed text changes.</summary>
    public string Version { get { RefreshIfChanged(); return _index.Version; } }

    /// <summary>The sections that answer a question best, most relevant first. Weak matches are left out.</summary>
    public IReadOnlyList<KnowledgeHit> Search(string query, int max = 4)
    {
        RefreshIfChanged();
        return _index.Search(query, max);
    }

    /// <summary>Reads the folder again if a file was added, removed or changed since the last check.</summary>
    public bool RefreshIfChanged(bool force = false)
    {
        if (_folder == null) return false;
        lock (_lock)
        {
            if (!force && DateTime.UtcNow - _checkedAt < RecheckEvery) return false;
            _checkedAt = DateTime.UtcNow;
            var files = Directory.Exists(_folder)
                ? Directory.GetFiles(_folder, "*.md").Where(f => !IsReadme(f)).OrderBy(f => f, StringComparer.Ordinal).ToArray()
                : [];
            var stamp = string.Join("|", files.Select(f => $"{Path.GetFileName(f)}:{File.GetLastWriteTimeUtc(f).Ticks}:{new FileInfo(f).Length}"));
            if (!force && stamp == _folderStamp) return false;
            _folderStamp = stamp;
            _index = files.Length == 0
                ? Index.Build(EmbeddedFiles())
                : Index.Build(files.Select(f => (Path.GetFileName(f), File.ReadAllText(f, Encoding.UTF8))));
            return true;
        }
    }

    private static bool IsReadme(string path) => Path.GetFileName(path).Equals("README.md", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<(string File, string Text)> EmbeddedFiles()
    {
        var asm = typeof(AccAIKnowledgeBase).Assembly;
        foreach (var name in asm.GetManifestResourceNames().Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            var file = name[ResourcePrefix.Length..];
            if (IsReadme(file)) continue;
            using var stream = asm.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            yield return (file, reader.ReadToEnd());
        }
    }

    /// <summary>Splits a Markdown file into its "## " sections; long sections are split again at blank lines.</summary>
    public static IEnumerable<KnowledgeChunk> Split(string file, string markdown)
    {
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var topic = lines.FirstOrDefault(l => l.StartsWith("# ", StringComparison.Ordinal))?[2..].Trim() ?? Path.GetFileNameWithoutExtension(file);
        string? section = null;
        var body = new StringBuilder();
        var n = 0;

        IEnumerable<KnowledgeChunk> Flush()
        {
            var text = body.ToString().Trim();
            body.Clear();
            if (section == null || text.Length == 0) yield break;
            foreach (var part in SplitLong(text))
            {
                n++;
                yield return new KnowledgeChunk($"{Path.GetFileNameWithoutExtension(file)}#{n}", file, topic, section, part, Screens(part));
            }
        }

        foreach (var line in lines)
        {
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                foreach (var c in Flush()) yield return c;
                section = line[3..].Trim();
            }
            else if (!line.StartsWith("# ", StringComparison.Ordinal))
            {
                body.AppendLine(line);
            }
        }
        foreach (var c in Flush()) yield return c;
    }

    private static IEnumerable<string> SplitLong(string text)
    {
        if (text.Length <= MaxChunkChars) { yield return text; yield break; }
        var current = new StringBuilder();
        foreach (var para in text.Split("\n\n"))
        {
            if (current.Length > 0 && current.Length + para.Length > MaxChunkChars)
            {
                yield return current.ToString().Trim();
                current.Clear();
            }
            current.AppendLine(para).AppendLine();
        }
        if (current.Length > 0) yield return current.ToString().Trim();
    }

    /// <summary>The screens (routes) a section refers to, written as (`/path`).</summary>
    public static IReadOnlyList<string> Screens(string text) =>
        ScreenRef().Matches(text).Select(m => m.Groups[1].Value).Distinct().ToList();

    [GeneratedRegex(@"`(/[a-z0-9\-/]*)`")]
    private static partial Regex ScreenRef();

    /// <summary>An immutable BM25 index over the chunks.</summary>
    private sealed class Index
    {
        private const double K1 = 1.2, B = 0.75;
        public IReadOnlyList<KnowledgeChunk> Chunks { get; }
        public string Version { get; }
        private readonly List<Dictionary<string, int>> _terms;
        private readonly Dictionary<string, int> _docFreq = new();
        private readonly double _avgLength;

        private Index(List<KnowledgeChunk> chunks, string version)
        {
            Chunks = chunks;
            Version = version;
            _terms = chunks.Select(c =>
            {
                // Headings count twice: a question usually names the task, which is the section title.
                var tokens = Tokenizer.Terms($"{c.Topic} {c.Section} {c.Section} {c.Text}");
                return tokens.GroupBy(t => t).ToDictionary(g => g.Key, g => g.Count());
            }).ToList();
            foreach (var t in _terms.SelectMany(d => d.Keys)) _docFreq[t] = _docFreq.GetValueOrDefault(t) + 1;
            _avgLength = _terms.Count == 0 ? 1 : _terms.Average(d => d.Values.Sum());
        }

        public static Index Build(IEnumerable<(string File, string Text)> files)
        {
            var list = files.ToList();
            var chunks = list.SelectMany(f => Split(f.File, f.Text)).ToList();
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                Encoding.UTF8.GetBytes(string.Join("\u0001", list.Select(f => f.File + "\u0002" + f.Text)))))[..12];
            return new Index(chunks, hash);
        }

        public IReadOnlyList<KnowledgeHit> Search(string query, int max)
        {
            var q = Tokenizer.Terms(query).Distinct().Where(_docFreq.ContainsKey).ToList();
            if (q.Count == 0 || Chunks.Count == 0) return [];
            var n = Chunks.Count;
            var scored = new List<KnowledgeHit>();
            for (int i = 0; i < n; i++)
            {
                var doc = _terms[i];
                var length = doc.Values.Sum();
                double score = 0;
                foreach (var t in q)
                {
                    if (!doc.TryGetValue(t, out var tf)) continue;
                    var idf = Math.Log(1 + (n - _docFreq[t] + 0.5) / (_docFreq[t] + 0.5));
                    score += idf * tf * (K1 + 1) / (tf + K1 * (1 - B + B * length / _avgLength));
                }
                if (score > 0) scored.Add(new KnowledgeHit(Chunks[i], score));
            }
            if (scored.Count == 0) return [];
            var best = scored.Max(h => h.Score);
            // Keep matches that are close to the best one, so a single shared word does not pull in unrelated help.
            return scored.Where(h => h.Score >= best * 0.45 && h.Score >= 0.5)
                .OrderByDescending(h => h.Score).Take(max).ToList();
        }
    }
}

/// <summary>Lower-cases, drops stop words and trims common Bulgarian endings, so "фактури", "фактурата" and "фактура" match.</summary>
public static class Tokenizer
{
    private static readonly HashSet<string> Stop = new(StringComparer.Ordinal)
    {
        "и", "в", "във", "на", "за", "от", "до", "с", "със", "по", "при", "към", "като", "че", "да", "се", "си", "не", "ли",
        "как", "какво", "кой", "коя", "кое", "кои", "къде", "кога", "защо", "мога", "може", "трябва", "ще", "е", "са", "съм",
        "сме", "сте", "бъде", "това", "този", "тази", "тези", "той", "тя", "те", "аз", "ние", "вие", "ми", "ни", "ви", "го",
        "я", "ги", "им", "му", "й", "а", "но", "или", "ако", "след", "преди", "без", "под", "над", "между", "също", "само",
        "всички", "всеки", "някой", "нещо", "има", "няма", "един", "една", "едно", "the", "a", "an", "to", "of", "in", "how",
        "accaiweb", "accai", "програмата", "програма",
    };

    // Longest first. Only removed when at least three letters remain.
    private static readonly string[] Endings =
    [
        "ищата", "ането", "енето", "ията", "ите", "ата", "ото", "ове", "ева", "ния", "ние", "ено", "ена", "ени", "ият", "ия",
        "ът", "та", "то", "те", "ен", "на", "но", "ни", "ия", "а", "я", "о", "е", "и", "ъ", "у", "ю",
    ];

    public static IEnumerable<string> Terms(string text)
    {
        var sb = new StringBuilder();
        foreach (var ch in text.ToLower(CultureInfo.GetCultureInfo("bg-BG")) + " ")
        {
            if (char.IsLetterOrDigit(ch)) { sb.Append(ch); continue; }
            if (sb.Length == 0) continue;
            var word = sb.ToString();
            sb.Clear();
            if (Stop.Contains(word)) continue;
            if (word.Length < 2 && !char.IsDigit(word[0])) continue;
            yield return Stem(word);
        }
    }

    public static string Stem(string word)
    {
        if (word.Any(char.IsDigit) || word.Length <= 3) return word;
        foreach (var e in Endings)
            if (word.Length - e.Length >= 3 && word.EndsWith(e, StringComparison.Ordinal)) { word = word[..^e.Length]; break; }
        return word.Length > 7 ? word[..7] : word;
    }
}
