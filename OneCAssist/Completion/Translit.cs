using System.Collections.Generic;
using System.Text;

namespace OneCAssist.Completion;

/// <summary>
/// Two ways people type Russian identifiers with Latin letters:
///  1. Wrong keyboard layout: "Cjj" typed on QWERTY = "Соо" on ЙЦУКЕН  -> <see cref="SwapLayout"/>.
///  2. Phonetic transliteration: "soobsch" = "сообщ"                    -> <see cref="ToLatin"/> (two schemes).
/// </summary>
internal static class Translit
{
    private const string Qwerty = "qwertyuiopasdfghjklzxcvbnm";
    private const string Jcuken = "йцукенгшщзфывапролдячсмить";

    public static bool IsLatin(string s)
    {
        foreach (char c in s) if (!(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z')) return false;
        return s.Length > 0;
    }

    /// <summary>Lower-case QWERTY letters -> ЙЦУКЕН letters; null if any char has no mapping.</summary>
    public static string? SwapLayout(string lower)
    {
        var sb = new StringBuilder(lower.Length);
        foreach (char c in lower)
        {
            int i = Qwerty.IndexOf(c);
            if (i < 0) return null;
            sb.Append(Jcuken[i]);
        }
        return sb.ToString();
    }

    private static readonly Dictionary<char, string> SchemeA = Build(
        "а a|б b|в v|г g|д d|е e|ё e|ж zh|з z|и i|й y|к k|л l|м m|н n|о o|п p|р r|с s|т t|у u|ф f|" +
        "х kh|ц ts|ч ch|ш sh|щ sch|ъ |ы y|ь |э e|ю yu|я ya");

    private static readonly Dictionary<char, string> SchemeB = Build(
        "а a|б b|в v|г g|д d|е e|ё yo|ж j|з z|и i|й j|к k|л l|м m|н n|о o|п p|р r|с s|т t|у u|ф f|" +
        "х h|ц c|ч ch|ш sh|щ shch|ъ |ы i|ь |э e|ю ju|я ja");

    private static Dictionary<char, string> Build(string spec)
    {
        var d = new Dictionary<char, string>();
        foreach (var pair in spec.Split('|')) d[pair[0]] = pair.Length > 2 ? pair[2..] : "";
        return d;
    }

    /// <summary>Lower-case Cyrillic -> Latin. Latin letters, digits, '_' pass through.</summary>
    public static string ToLatin(string lower, bool schemeB)
    {
        var map = schemeB ? SchemeB : SchemeA;
        var sb = new StringBuilder(lower.Length + 8);
        foreach (char c in lower) sb.Append(map.TryGetValue(c, out var s) ? s : c.ToString());
        return sb.ToString();
    }
}
