namespace Patchbay.Host.Core;

/// <summary>
/// Comparator ranges supported by the v1 host: whitespace-separated comparators are AND,
/// "||" separates OR alternatives. Operators: >=, >, <=, <, = (or a bare version).
/// Caret, tilde, wildcard and hyphen ranges are intentionally rejected in v1.
/// </summary>
public sealed class SemanticVersionRange
{
    private readonly IReadOnlyList<IReadOnlyList<Comparator>> alternatives;

    private SemanticVersionRange(IReadOnlyList<IReadOnlyList<Comparator>> alternatives)
    {
        this.alternatives = alternatives;
    }

    public static bool TryParse(string? text, out SemanticVersionRange? range, out string? error)
    {
        range = null;
        error = null;
        if (string.IsNullOrWhiteSpace(text) || text.Length > 1024)
        {
            error = "Version range is empty or too long.";
            return false;
        }

        var parsedAlternatives = new List<IReadOnlyList<Comparator>>();
        foreach (var rawAlternative in text.Split("||", StringSplitOptions.None))
        {
            var alternative = rawAlternative.Trim();
            if (alternative.Length == 0)
            {
                error = "Version range contains an empty alternative.";
                return false;
            }

            var comparators = new List<Comparator>();
            var index = 0;
            while (index < alternative.Length)
            {
                while (index < alternative.Length && char.IsWhiteSpace(alternative[index]))
                {
                    index++;
                }

                if (index >= alternative.Length)
                {
                    break;
                }

                var op = "=";
                if (alternative[index] is '>' or '<' or '=')
                {
                    var first = alternative[index++];
                    if (index < alternative.Length && alternative[index] == '=')
                    {
                        op = first.ToString() + "=";
                        index++;
                    }
                    else
                    {
                        op = first.ToString();
                    }
                }

                while (index < alternative.Length && char.IsWhiteSpace(alternative[index]))
                {
                    index++;
                }

                var start = index;
                while (index < alternative.Length && !char.IsWhiteSpace(alternative[index]))
                {
                    index++;
                }

                var token = alternative[start..index];
                if (!SemanticVersion.TryParse(token, out var version))
                {
                    error = "Invalid version token in range: " + token;
                    return false;
                }

                comparators.Add(new Comparator(op, version!));
            }

            if (comparators.Count == 0)
            {
                error = "Version range alternative has no comparators.";
                return false;
            }

            parsedAlternatives.Add(comparators);
        }

        range = new SemanticVersionRange(parsedAlternatives);
        return true;
    }

    public bool Satisfies(SemanticVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);
        foreach (var alternative in alternatives)
        {
            var all = true;
            foreach (var comparator in alternative)
            {
                var comparison = version.CompareTo(comparator.Version);
                var matches = comparator.Operator switch
                {
                    "=" => comparison == 0,
                    ">" => comparison > 0,
                    ">=" => comparison >= 0,
                    "<" => comparison < 0,
                    "<=" => comparison <= 0,
                    _ => false,
                };
                if (!matches)
                {
                    all = false;
                    break;
                }
            }

            if (all)
            {
                return true;
            }
        }

        return false;
    }

    private sealed record Comparator(string Operator, SemanticVersion Version);
}
