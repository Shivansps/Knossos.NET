using Knossos.NET.Classes.Helpers;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Knossos.NET.Classes.ModEditor
{
    internal static class DlcVersionConstraint
    {
        internal const string Separator = " && ";
        private const int MaxCompactLength = 32;
        private const string Number = @"(?:0|[1-9][0-9]*)";
        private const string Version = @"(?<core>" + Number + @"\." + Number + @"\." + Number + @")"
            + @"(?:-(?<pre>[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?";
        private static readonly Regex versionPattern = new(@"\A" + Version + @"\z", RegexOptions.CultureInvariant);
        private static readonly Regex termPattern = new(
            @"\G\s*(?<op>==|>=|<=|=|>|<|~)?\s*(?<version>" + Version + @")(?=\s|\z)",
            RegexOptions.CultureInvariant);

        internal static bool TryNormalize(string? expression, out string? normalized)
        {
            normalized = null;
            return IsAny(expression) || Parse(expression!, out normalized) != null;
        }

        internal static bool Matches(string? expression, string version)
        {
            if (IsAny(expression)) return true;
            var terms = Parse(expression!, out _);
            var candidate = versionPattern.Match(version);
            return terms != null && IsValidVersion(candidate) && terms.All(term => MatchesTerm(term, candidate));
        }

        internal static (string Operator, string Version)[]? GetComparisons(string? expression)
        {
            if (IsAny(expression)) return Array.Empty<(string, string)>();
            return Parse(expression!, out _)?.Select(term =>
            {
                var op = term.Groups["op"].Value;
                return (op is "" or "=" ? "==" : op, term.Groups["version"].Value);
            }).ToArray();
        }

        private static bool IsAny(string? expression) => string.IsNullOrWhiteSpace(expression)
            || string.Equals(expression.Trim(), "any", StringComparison.OrdinalIgnoreCase);

        private static IReadOnlyList<Match>? Parse(string expression, out string? normalized)
        {
            normalized = null;
            var parts = expression.Split("&&", StringSplitOptions.TrimEntries);
            var terms = new List<Match>();
            foreach (var part in parts)
            {
                var matches = termPattern.Matches(part);
                if (matches.Count == 0 || (parts.Length > 1 && matches.Count != 1)
                    || matches.Sum(term => term.Length) != part.Length || !matches.All(IsValidVersion))
                    return null;
                terms.AddRange(matches);
            }
            var canonical = terms.Select(term =>
                (term.Groups["op"].Value == "=" ? "==" : term.Groups["op"].Value) + term.Groups["version"].Value).ToArray();
            if (canonical.Sum(term => term.Length) + canonical.Length - 1 > MaxCompactLength) return null;
            normalized = string.Join(Separator, canonical);
            return terms;
        }

        private static bool IsValidVersion(Match match) => match.Success && Prerelease(match)
            .All(part => part.Length < 2 || part[0] != '0' || !part.All(char.IsDigit));

        private static string[] Prerelease(Match match) => match.Groups["pre"].Success
            ? match.Groups["pre"].Value.Split('.') : Array.Empty<string>();

        private static bool MatchesTerm(Match term, Match candidate)
        {
            var left = candidate.Groups["core"].Value.Split('.');
            var right = term.Groups["core"].Value.Split('.');
            var order = CompareCore(left, right);
            if (order == 0) order = ComparePrerelease(Prerelease(candidate), Prerelease(term));

            return term.Groups["op"].Value switch
            {
                ">" => order > 0,
                ">=" => order >= 0,
                "<" => order < 0,
                "<=" => order <= 0,
                "~" => left[0] == right[0] && left[1] == right[1] && order >= 0,
                _ => order == 0
            };
        }

        internal static int CompareVersions(string left, string right)
        {
            var a = versionPattern.Match(left);
            var b = versionPattern.Match(right);
            if (!IsValidVersion(a) || !IsValidVersion(b)) return SemanticVersion.Compare(left, right);
            var order = CompareCore(a.Groups["core"].Value.Split('.'), b.Groups["core"].Value.Split('.'));
            return order == 0 ? ComparePrerelease(Prerelease(a), Prerelease(b)) : order;
        }

        private static int CompareCore(string[] left, string[] right)
        {
            for (var i = 0; i < left.Length; i++)
            {
                var order = CompareNumber(left[i], right[i]);
                if (order != 0) return order;
            }
            return 0;
        }

        private static int CompareNumber(string left, string right) =>
            left.Length == right.Length ? string.CompareOrdinal(left, right) : left.Length.CompareTo(right.Length);

        private static int ComparePrerelease(string[] left, string[] right)
        {
            if (left.Length == 0 || right.Length == 0)
                return right.Length.CompareTo(left.Length);

            for (var i = 0; i < Math.Min(left.Length, right.Length); i++)
            {
                var leftNumeric = left[i].All(char.IsDigit);
                var rightNumeric = right[i].All(char.IsDigit);
                var order = leftNumeric != rightNumeric ? rightNumeric.CompareTo(leftNumeric)
                    : leftNumeric ? CompareNumber(left[i], right[i]) : string.CompareOrdinal(left[i], right[i]);
                if (order != 0) return order;
            }
            return left.Length.CompareTo(right.Length);
        }
    }
}
