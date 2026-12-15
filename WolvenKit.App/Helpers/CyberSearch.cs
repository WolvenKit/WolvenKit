using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace WolvenKit.App.Helpers;

/// <summary>
/// The Asset Browser's search ("cybersearch"), for any list of names or paths.
/// <list type="bullet">
/// <item>Words separated by spaces match in that order, with anything between them: <c>pwa tshirt mesh</c>.</item>
/// <item><c>!word</c> leaves out what has it, <c>a|b</c> is either, <c>.mesh</c> is the extension.</item>
/// <item><c>&gt;</c> refines the result of what is before it: <c>tshirt &gt; !dec</c>.</item>
/// <item><c>r:</c> regular expression, <c>@:</c> or <c>path:</c> the text exactly, <c>h:</c> hash.</item>
/// <item>Game files only: <c>a:</c> archive, <c>uses:</c> (<c>u:</c>) files using a file, <c>used_by:</c> (<c>ub:</c>)
/// files a file uses, from the Wolvenkit Resources database.</item>
/// </list>
/// </summary>
public static class CyberSearch
{
    public enum RefinementKind
    {
        /// <summary>Words in order (with !exclusions, a|b, .extension).</summary>
        Pattern,
        Regex,
        /// <summary>The text exactly (case-sensitive).</summary>
        Verbatim,
        Hash,
        /// <summary>The archive a game file is in (by name).</summary>
        Archive,
        /// <summary>Files using the file named by <see cref="Refinement.Argument"/>.</summary>
        Uses,
        /// <summary>Files the file named by <see cref="Refinement.Argument"/> uses.</summary>
        UsedBy,
    }

    /// <summary>One step of a search (the parts between '&gt;').</summary>
    /// <param name="Kind">What it matches.</param>
    /// <param name="Argument">The text after the prefix (archive name, file path...).</param>
    /// <param name="TextMatch">For Pattern, Regex and Verbatim: whether a name matches.</param>
    /// <param name="Hash">For Hash: the hash.</param>
    public sealed record Refinement(RefinementKind Kind, string Argument, Func<string, bool>? TextMatch, ulong Hash = 0);

    private const RegexOptions s_regexpOpts = RegexOptions.Compiled | RegexOptions.IgnoreCase;
    private static readonly TimeSpan s_regexpSafetyTimeout = TimeSpan.FromSeconds(60);

    private enum TermType
    {
        Unknown,
        Include,
        Exclude,
    }

    private readonly record struct Term(TermType Type, string Pattern, string? NegationPattern);

    // Refinement type matchers
    private static readonly Regex s_refinementSeparator = new(@"\s*>\s*", s_regexpOpts, s_regexpSafetyTimeout);
    private static readonly Regex s_isHashRefinement = new("^h(?:ash)?:(?<numbers>\\d+)$", s_regexpOpts, s_regexpSafetyTimeout);
    private static readonly Regex s_isRegexRefinement = new("^r(?:egexp?)?:(?<pattern>.*)$", s_regexpOpts, s_regexpSafetyTimeout);
    private static readonly Regex s_isArchivePathRefinement = new("^a(?:rchive)?:(?<archivepath>.*)$", s_regexpOpts, s_regexpSafetyTimeout);
    private static readonly Regex s_isUsedByRefinement = new("^(?:used_by|ub):(?<filepath>.+)$", s_regexpOpts, s_regexpSafetyTimeout);
    private static readonly Regex s_isUsesRefinement = new("^(?:uses|using|u):(?<filepath>.+)$", s_regexpOpts, s_regexpSafetyTimeout);
    private static readonly Regex s_isVerbatimRefinement = new("^(?:@:?|path:)(?<verbatim>.*)$", s_regexpOpts, s_regexpSafetyTimeout);

    // Term to refinement pattern conversion regexps
    private static readonly Regex s_whitespace = new("\\s+", s_regexpOpts, s_regexpSafetyTimeout);
    private static readonly Regex s_pathSeparator = new("(^|\\G|\\w)(?:\\\\|/)(\\w+|$)", s_regexpOpts, s_regexpSafetyTimeout);
    private const string s_pathNormalized = "$1\\\\$2";
    private static readonly Regex s_extensionDot = new("(^|\\G|\\||\\w)\\.(?<term>\\w+?)", s_regexpOpts, s_regexpSafetyTimeout);
    private const string s_extensionDotEscaped = "$1\\.${term}";
    private static readonly Regex s_or = new("\\|", s_regexpOpts, s_regexpSafetyTimeout);

    private static readonly Regex s_negation = new("^(?'Open'\\(\\?:)*\\!(?<term>.+?)(?'Close-Open'\\))*$", s_regexpOpts,
        s_regexpSafetyTimeout);

    private static readonly Regex s_squashExtraWilds = new("((\\(\\?:)?\\.\\*\\??\\)?){2,}", s_regexpOpts, s_regexpSafetyTimeout);

    /// <summary>The search's steps, in order. Throws on an invalid regular expression (r:).</summary>
    public static IReadOnlyList<Refinement> Parse(string query) =>
        string.IsNullOrWhiteSpace(query)
            ? []
            : s_refinementSeparator.Split(query.Trim())
                .Where(part => part.Length > 0)
                .Select(ParseRefinement)
                .ToList();

    /// <summary>
    /// A matcher for names or paths: true when every step matches. Hash steps match the hash <paramref name="hashOf"/>
    /// gives (nothing without it); archive and file relation steps only apply to game files and are left out.
    /// An empty search matches everything; an invalid one (a broken r: expression) matches the text plainly.
    /// </summary>
    public static Func<string, bool> CompileText(string query, Func<string, ulong>? hashOf = null) =>
        Compile(query, static text => text, hashOf);

    /// <summary>
    /// A matcher for list items: <paramref name="textOf"/> gives the name or path the words are looked for in,
    /// <paramref name="hashOf"/> the hash h: steps compare (nothing matches them without it).
    /// </summary>
    public static Func<T, bool> Compile<T>(string query, Func<T, string> textOf, Func<T, ulong>? hashOf = null)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return static _ => true;
        }

        IReadOnlyList<Refinement> refinements;
        try
        {
            refinements = Parse(query);
        }
        catch (ArgumentException)
        {
            var plain = query.Trim();
            return item => textOf(item).Contains(plain, StringComparison.OrdinalIgnoreCase);
        }

        var checks = new List<Func<T, bool>>();
        foreach (var refinement in refinements)
        {
            switch (refinement.Kind)
            {
                case RefinementKind.Pattern:
                case RefinementKind.Regex:
                case RefinementKind.Verbatim:
                    var textMatch = refinement.TextMatch!;
                    checks.Add(item => textMatch(textOf(item)));
                    break;
                case RefinementKind.Hash:
                    var hash = refinement.Hash;
                    checks.Add(hashOf is null ? static _ => false : item => hashOf(item) == hash);
                    break;
                case RefinementKind.Archive:
                case RefinementKind.Uses:
                case RefinementKind.UsedBy:
                default:
                    break;
            }
        }

        if (checks.Count == 1)
        {
            return checks[0];
        }

        // Avoid allocating a capturing predicate for every candidate.
        return item =>
        {
            foreach (var check in checks)
            {
                if (!check(item))
                {
                    return false;
                }
            }

            return true;
        };
    }

    private static Refinement ParseRefinement(string refinementString)
    {
        var hashMatch = s_isHashRefinement.Match(refinementString).Groups["numbers"].Value;
        if (!string.IsNullOrEmpty(hashMatch) && ulong.TryParse(hashMatch, NumberStyles.None, CultureInfo.InvariantCulture, out var hash))
        {
            return new Refinement(RefinementKind.Hash, hashMatch, null, hash);
        }

        var regexMatch = s_isRegexRefinement.Match(refinementString).Groups["pattern"].Value;
        if (!string.IsNullOrEmpty(regexMatch))
        {
            var regex = new Regex(regexMatch, s_regexpOpts, s_regexpSafetyTimeout);
            return new Refinement(RefinementKind.Regex, regexMatch, regex.IsMatch);
        }

        var archivePathMatch = s_isArchivePathRefinement.Match(refinementString).Groups["archivepath"].Value;
        if (!string.IsNullOrEmpty(archivePathMatch))
        {
            return new Refinement(RefinementKind.Archive, archivePathMatch, null);
        }

        var usedByMatch = s_isUsedByRefinement.Match(refinementString).Groups["filepath"].Value;
        if (!string.IsNullOrEmpty(usedByMatch))
        {
            return new Refinement(RefinementKind.UsedBy, NormalizePath(usedByMatch), null);
        }

        var usesMatch = s_isUsesRefinement.Match(refinementString).Groups["filepath"].Value;
        if (!string.IsNullOrEmpty(usesMatch))
        {
            return new Refinement(RefinementKind.Uses, NormalizePath(usesMatch), null);
        }

        var verbatimMatch = s_isVerbatimRefinement.Match(refinementString).Groups["verbatim"].Value;
        if (!string.IsNullOrEmpty(verbatimMatch))
        {
            var verbatim = verbatimMatch.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
            return new Refinement(RefinementKind.Verbatim, verbatim, text => text.Contains(verbatim, StringComparison.Ordinal));
        }

        return PatternRefinement(refinementString);
    }

    private static string NormalizePath(string path) => path.Trim().Trim('"').Replace('/', '\\');

    private static Refinement PatternRefinement(string refinementString)
    {
        // Only plain identifiers are literal. Leave operators and path syntax to the pattern parser.
        if (refinementString.AsSpan().IndexOfAnyExcept(
            "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_") < 0)
        {
            return new Refinement(RefinementKind.Pattern, refinementString,
                text => text.Contains(refinementString, StringComparison.OrdinalIgnoreCase));
        }

        var terms = s_whitespace
            .Split(refinementString)
            .Where(term => term.Length > 0)
            .Select(term => new Term(TermType.Unknown, term, null))
            .Select(NormalizePathSeparators)
            .Select(PreserveExtensionDotMatch)
            .Select(LimitOrToOneTermOnly)
            .Select(AllowExcludingTerm)
            .ToArray();

        var searchContainsExclusion = terms.Any(term => term.Type == TermType.Exclude);

        var pattern = s_squashExtraWilds.Replace(
            $"^.*?{string.Join(".*?", terms.Select(term => term.Pattern))}.*$", ".*?");

        var patternWithoutExcludedTerms = s_squashExtraWilds.Replace(
            $"^.*?{string.Join(".*?", terms.Select(term => term.NegationPattern ?? term.Pattern))}.*$", ".*?");

        var regex = new Regex(pattern, s_regexpOpts, s_regexpSafetyTimeout);
        if (!searchContainsExclusion)
        {
            return new Refinement(RefinementKind.Pattern, refinementString, regex.IsMatch);
        }

        // only exclusions in this step (!dec): nothing else to match
        if (patternWithoutExcludedTerms == "^.*?$")
        {
            return new Refinement(RefinementKind.Pattern, refinementString, text => !regex.IsMatch(text));
        }

        // Negative regexps are extremely fraught even when not synthesized, so instead we simply fail on a negative
        // match (with the corresponding positive match so that we know the refinement is otherwise satisfied).
        var withoutExcluded = new Regex(patternWithoutExcludedTerms, s_regexpOpts, s_regexpSafetyTimeout);
        return new Refinement(RefinementKind.Pattern, refinementString,
            text => !regex.IsMatch(text) && withoutExcluded.IsMatch(text));
    }

    private static Term NormalizePathSeparators(Term term) =>
        term with { Pattern = s_pathSeparator.Replace(term.Pattern, s_pathNormalized) };

    private static Term PreserveExtensionDotMatch(Term term) =>
        term with { Pattern = s_extensionDot.Replace(term.Pattern, s_extensionDotEscaped) };

    private static Term LimitOrToOneTermOnly(Term term) =>
        s_or.IsMatch(term.Pattern) ? term with { Pattern = $"(?:{term.Pattern})" } : term;

    private static Term AllowExcludingTerm(Term term) =>
        !s_negation.IsMatch(term.Pattern)
            ? term with { Type = TermType.Include }
            : term with
            {
                Type = TermType.Exclude,
                Pattern = s_negation.Replace(term.Pattern, "(?:${term})"),
                NegationPattern = s_negation.Replace(term.Pattern, "")
            };
}
