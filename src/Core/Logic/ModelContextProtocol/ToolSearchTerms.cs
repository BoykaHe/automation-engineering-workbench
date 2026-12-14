using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TiaMcp.Logic.ModelContextProtocol
{
    public static class ToolSearchTerms
    {
        private static readonly Lazy<Func<string, IEnumerable<string>>> TranslateRun = new Lazy<Func<string, IEnumerable<string>>>(LoadTranslator);

        // BMP and supplementary CJK ideographs. A run boundary also separates adjacent English words.
        private static readonly Regex IdeographRuns = new Regex(@"((?:[\u3007\u3400-\u4DBF\u4E00-\u9FFF\uF900-\uFAFF]|[\uD840-\uD88F][\uDC00-\uDFFF])+)");
        private static readonly char[] Separators = {
            ' ', ',', ';', '\t', '\r', '\n',
            '\uFF0C', '\u3001', '\uFF1B', '\u3002', '\uFF01', '\uFF1F', '\uFF08', '\uFF09', '\uFF1A', '\u3000',
        };

        private static Func<string, IEnumerable<string>> LoadTranslator()
        {
            const string resource = "TiaMcp.ToolSearchTerms.json";
            using var stream = typeof(ToolSearchTerms).Assembly.GetManifestResourceStream(resource)
                ?? throw new InvalidOperationException("Missing embedded resource " + resource);
            var vocabulary = JsonSerializer.Deserialize<Dictionary<string, string>>(stream)
                ?? throw new JsonException("Expected a vocabulary object in " + resource);
            // Capture the longest vocabulary matches so Split keeps both them and any intervening unknown text.
            var knownTerms = new Regex("(" + string.Join("|", vocabulary.Keys.OrderByDescending(key => key.Length).Select(Regex.Escape)) + ")");
            return run => knownTerms.Split(run).Where(word => word.Length > 0)
                .Select(word => vocabulary.TryGetValue(word, out var translation) ? translation : word);
        }

        public readonly struct TermGroup
        {
            public TermGroup(string[] terms, bool chinese)
            {
                Terms = terms;
                Chinese = chinese;
            }

            public string[] Terms { get; }

            public bool Chinese { get; }
        }

        public static TermGroup[] ExpandGroups(string? query) => ExpandGroups(query, out _);

        private static TermGroup[] ExpandGroups(string? query, out bool containsCjk)
        {
            // Split retains captured ideograph runs at odd indices, even when they touch English words.
            var parts = IdeographRuns.Split(query ?? "");
            containsCjk = parts.Length > 1;
            var seen = containsCjk ? new HashSet<string>(StringComparer.Ordinal) : null;
            var groups = new List<TermGroup>();
            for (int i = 0; i < parts.Length; i++)
            {
                bool chinese = i % 2 != 0;
                var words = chinese ? TranslateRun.Value(parts[i]) : parts[i].Split(Separators, StringSplitOptions.RemoveEmptyEntries);
                foreach (string word in words)
                {
                    var terms = word.Split(' ').Select(term => term.Trim().ToLowerInvariant())
                        .Where(term => term.Length > 0 && (seen == null || seen.Add(term))).ToArray();
                    if (terms.Length > 0) groups.Add(new TermGroup(terms, chinese));
                }
            }
            return groups.ToArray();
        }

        public static string[] Expand(string? query, out bool containsCjk) =>
            ExpandGroups(query, out containsCjk).SelectMany(group => group.Terms).ToArray();
    }
}
