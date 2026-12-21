namespace SAV.Localization;

/// <summary>
/// The reading direction of a piece of user text, judged from its own
/// characters rather than from the interface language.
///
/// <para>Account names are the user's, not SAV's: an English persona name
/// inside the Arabic interface, or an Arabic alias inside the English one, is
/// ordinary. Laid out in the interface's direction, an English name in Arabic
/// had its ellipsis on the wrong end ("...Old preview la") and any trailing
/// punctuation moved to the front. The rule is the Unicode one browsers use
/// for <c>dir="auto"</c>: the first strong character decides.</para>
/// </summary>
public static class Bidi
{
    /// <summary>
    /// True when the first strongly directional character is right-to-left,
    /// false when it is left-to-right, null when there is none (digits,
    /// punctuation, an empty string) -- the caller then keeps the interface's
    /// own direction.
    /// </summary>
    public static bool? IsRightToLeft(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        foreach (var c in text)
        {
            if (IsStrongRightToLeft(c)) return true;
            if (char.IsLetter(c)) return false;
        }
        return null;
    }

    /// <summary>
    /// Whether text should be aligned to the end of its OWN direction so that
    /// it sits at the start edge of the interface: an English name in the
    /// Arabic interface reads left to right but lines up on the right, with the
    /// rest of the card. Text with no strong character follows the interface.
    /// </summary>
    public static bool AlignsToOwnEnd(string? text, bool interfaceIsRightToLeft) =>
        IsRightToLeft(text) is { } rtl && rtl != interfaceIsRightToLeft;

    // Hebrew, Arabic, Syriac, Thaana, NKo, Samaritan, Mandaic, Arabic
    // Extended, and the Hebrew and Arabic presentation forms.
    private static bool IsStrongRightToLeft(char c) =>
        c is >= '\u0590' and <= '\u08FF'
          or >= '\uFB1D' and <= '\uFDFF'
          or >= '\uFE70' and <= '\uFEFF'
        && char.IsLetter(c);
}
