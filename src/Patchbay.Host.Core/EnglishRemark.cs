namespace Patchbay.Host.Core;

/// <summary>Language policy for remarks and explanatory fields (architecture invariant 6).</summary>
public static class EnglishRemark
{
    /// <summary>
    /// True when the text is non-empty printable ASCII with at least one ASCII letter.
    /// Line breaks and tabs are tolerated for multi-line remarks; non-ASCII characters are rejected.
    /// </summary>
    public static bool IsEnglish(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        var hasLetter = false;
        foreach (var ch in text)
        {
            if (ch is >= 'a' and <= 'z' or >= 'A' and <= 'Z')
            {
                hasLetter = true;
                continue;
            }

            if (ch is >= ' ' and <= '~' or '\n' or '\r' or '\t')
            {
                continue;
            }

            return false;
        }

        return hasLetter;
    }
}
