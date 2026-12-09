using System.Text.RegularExpressions;

namespace FlappyServer;

internal static partial class ProfanityFilter
{
    private const string Words =
        @"(?:a[s5][s5]hole[s5]?|a[s5][s5](?:es)?|b[a4]st[a4]rd[s5]?|b[i1!]tch(?:e[s5]|y)?|bull[s5]h[i1!]t|" +
        @"c[o0]ck[s5]?|cr[a4]p(?:py)?|c[uü]nt[s5]?|d[a4]mn(?:ed|it)?|d[i1!]ck[s5]?|d[o0]uche(?:b[a4]g)?[s5]?|" +
        @"f[uü]ck(?:ed|er[s5]?|ing|in|[s5])?|m[o0]therf[uü]ck(?:er[s5]?|ing)|p[i1!]ss(?:ed|ing)?|" +
        @"pu[s5][s5]y|pu[s5][s5]ie[s5]|[s5]h[i1!]t(?:[s5]|ty|ting|he[a4]d[s5]?|l[o0]rd[s5]?)?|" +
        @"[s5]lut[s5]?|tw[a4]t[s5]?|wh[o0]re[s5]?)";

    // Letters and digits delimit chat words. Usernames can attach digits to a
    // word, and a few explicit terms commonly appear inside joined handles.
    [GeneratedRegex(@"(?<![\p{L}\p{M}\p{N}])" + Words + @"(?![\p{L}\p{M}\p{N}])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ChatWords();

    [GeneratedRegex(@"(?<![\p{L}\p{M}])" + Words + @"(?![\p{L}\p{M}])" +
        @"|f[uü]ck|b[i1!]tch|bull[s5]h[i1!]t|[s5]h[i1!]t(?:he[a4]d|l[o0]rd)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UsernameWords();

    public static bool IsProfaneUsername(string name) => UsernameWords().IsMatch(name);

    public static string CensorChat(string text) =>
        ChatWords().Replace(text, match => new string('*', match.Length));
}
