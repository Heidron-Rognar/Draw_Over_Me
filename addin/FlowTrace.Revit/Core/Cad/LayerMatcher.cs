using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using FlowTrace.Core.Config;
using FlowTrace.Core.Model;

namespace FlowTrace.Core.Cad
{
    public sealed class LayerMatch
    {
        public string Layer { get; set; }
        public TraceSystem System { get; set; }
        public string MatchedBy { get; set; }
        public string FixedSize { get; set; }
        public double Confidence { get; set; }
        public bool Ignored { get; set; }
        /// <summary>True when matched by an exact rule written by the user (vs generic wildcard defaults).</summary>
        public bool IsExplicitRule { get; set; }
        public string Note { get; set; }

        public static LayerMatch Unmapped(string layer)
        {
            return new LayerMatch
            {
                Layer = layer,
                System = TraceSystem.Unknown,
                MatchedBy = "",
                Confidence = 0,
                Ignored = false
            };
        }
    }

    /// <summary>
    /// Maps a CAD layer name onto a trace system using the ordered rule list in the config.
    /// First enabled rule wins, which keeps behaviour predictable when patterns overlap.
    /// </summary>
    public sealed class LayerMatcher
    {
        private readonly List<CompiledRule> _rules = new List<CompiledRule>();
        private readonly Dictionary<string, LayerMatch> _cache = new Dictionary<string, LayerMatch>(StringComparer.OrdinalIgnoreCase);

        public LayerMatcher(FlowTraceConfig config)
        {
            if (config == null || config.Layers == null)
            {
                return;
            }
            foreach (LayerRule rule in config.Layers)
            {
                if (rule == null || !rule.Enabled || string.IsNullOrWhiteSpace(rule.Pattern))
                {
                    continue;
                }
                Regex regex = BuildRegex(rule);
                if (regex == null)
                {
                    continue;
                }
                TraceSystem system = TraceSystems.Parse(rule.System);
                _rules.Add(new CompiledRule
                {
                    Rule = rule,
                    Regex = regex,
                    System = system
                });
            }
        }

        public int RuleCount
        {
            get { return _rules.Count; }
        }

        public LayerMatch Match(string layer)
        {
            string name = layer ?? "";
            LayerMatch cached;
            if (_cache.TryGetValue(name, out cached))
            {
                return cached;
            }

            LayerMatch match = LayerMatch.Unmapped(name);
            foreach (CompiledRule compiled in _rules)
            {
                if (!compiled.Regex.IsMatch(name))
                {
                    continue;
                }
                match.System = compiled.System;
                match.Ignored = compiled.System == TraceSystem.Ignore;
                match.IsExplicitRule = string.Equals(compiled.Rule.Match, "exact", StringComparison.OrdinalIgnoreCase);
                match.FixedSize = compiled.Rule.Size;
                match.Note = compiled.Rule.Note;
                match.MatchedBy = compiled.Rule.Match + ":" + compiled.Rule.Pattern;
                match.Confidence = compiled.Rule.Match == "regex" ? 0.9 : 0.95;
                break;
            }

            _cache[name] = match;
            return match;
        }

        private static Regex BuildRegex(LayerRule rule)
        {
            string pattern = rule.Pattern ?? "";
            string kind = (rule.Match ?? "wildcard").Trim().ToLowerInvariant();
            try
            {
                switch (kind)
                {
                    case "exact":
                        return new Regex("^" + Regex.Escape(pattern) + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                    case "contains":
                        return new Regex(Regex.Escape(pattern), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                    case "regex":
                        return new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                    default:
                        return new Regex("^" + WildcardToRegex(pattern) + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                }
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        private static string WildcardToRegex(string wildcard)
        {
            StringBuilder builder = new StringBuilder();
            foreach (char c in wildcard)
            {
                if (c == '*')
                {
                    builder.Append(".*");
                }
                else if (c == '?')
                {
                    builder.Append('.');
                }
                else
                {
                    builder.Append(Regex.Escape(c.ToString()));
                }
            }
            return builder.ToString();
        }

        private sealed class CompiledRule
        {
            public LayerRule Rule;
            public Regex Regex;
            public TraceSystem System;
        }
    }
}
