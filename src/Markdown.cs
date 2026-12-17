using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Sharp
{
    static class Md
    {
        internal const byte Bold = 1, Italic = 2, Strike = 4, Code = 8, Hi = 32;

        // Inline images: RichEdit renders a \pict as a plain space in .Text, so each
        // picture carries an invisible sentinel right after it; the sentinel marks the
        // slot where the markdown image reference is re-emitted on save.
        internal const char Mark = '\uFEFF';
        internal const byte Pic = 16;

        internal class Doc
        {
            internal string Text;
            internal List<byte> Styles;
        }

        internal static Doc Parse(string src)
        {
            var sb = new StringBuilder(src.Length);
            var st = new List<byte>(src.Length);
            // Fenced code blocks (``` lines and everything between) are verbatim; inline
            // markers are only read in the stretches between them.
            bool[] fence = FenceMask(src);
            int i = 0;
            while (i < src.Length)
            {
                int j = i;
                if (fence[i])
                {
                    while (j < src.Length && fence[j]) j++;
                    for (int k = i; k < j; k++) { sb.Append(src[k]); st.Add(0); }
                }
                else
                {
                    while (j < src.Length && !fence[j]) j++;
                    Walk(src, i, j, 0, sb, st);
                }
                i = j;
            }
            return new Doc { Text = sb.ToString(), Styles = st };
        }

        static bool IsFenceLine(string s, int ls, int le)
        {
            int k = ls;
            while (k < le && (s[k] == ' ' || s[k] == '\t')) k++;
            return k + 3 <= le && (s[k] == '`' || s[k] == '~') && s[k + 1] == s[k] && s[k + 2] == s[k];
        }

        // True for every character that belongs to a fenced code block, fence lines and
        // their line breaks included. An unclosed fence runs to the end of the text.
        internal static bool[] FenceMask(string s)
        {
            var m = new bool[s.Length];
            char delimiter = '\0';
            int ls = 0;
            while (ls <= s.Length)
            {
                int le = s.IndexOf('\n', ls);
                if (le < 0) le = s.Length;
                bool f = IsFenceLine(s, ls, le);
                bool mark = delimiter != '\0' || f;
                if (f)
                {
                    char c = s[ls + (s.Substring(ls, le - ls).Length - s.Substring(ls, le - ls).TrimStart(' ', '\t').Length)];
                    if (delimiter == '\0') delimiter = c;
                    else if (delimiter == c) delimiter = '\0';
                }
                if (mark)
                    for (int k = ls; k < le || (k == le && le < s.Length); k++) m[k] = true;
                if (le >= s.Length) break;
                ls = le + 1;
            }
            return m;
        }

        // A fenced code block. Open is the start of its opening ``` line, Body the start of
        // the line after it, Close the start of its closing ``` line (the text's length
        // when it never closes), Info the language word after the opening ```, lower case.
        internal struct Fence
        {
            internal int Open, Body, Close;
            internal string Info;
            internal bool Closed;
        }

        // Every fenced block in s, by the same rules as FenceMask.
        internal static List<Fence> Fences(string s)
        {
            var r = new List<Fence>();
            char delimiter = '\0';
            var cur = new Fence();
            int ls = 0;
            while (ls <= s.Length)
            {
                int le = s.IndexOf('\n', ls);
                if (le < 0) le = s.Length;
                if (IsFenceLine(s, ls, le))
                {
                    int k = ls;
                    while (s[k] == ' ' || s[k] == '\t') k++;
                    char c = s[k];
                    if (delimiter == '\0')
                    {
                        delimiter = c;
                        cur = new Fence { Open = ls, Body = Math.Min(le + 1, s.Length), Close = s.Length, Info = InfoWord(s, k, le) };
                    }
                    else if (delimiter == c)
                    {
                        delimiter = '\0';
                        cur.Close = ls;
                        cur.Closed = true;
                        r.Add(cur);
                    }
                }
                if (le >= s.Length) break;
                ls = le + 1;
            }
            if (delimiter != '\0') r.Add(cur);
            return r;
        }

        // "```Python title" -> "python"; "``` {.js}" -> "js".
        static string InfoWord(string s, int k, int le)
        {
            char c = s[k];
            while (k < le && s[k] == c) k++;
            while (k < le && (s[k] == ' ' || s[k] == '\t' || s[k] == '{' || s[k] == '.')) k++;
            int e = k;
            while (e < le && !char.IsWhiteSpace(s[e]) && s[e] != '}' && s[e] != ',') e++;
            return e > k ? s.Substring(k, e - k).ToLowerInvariant() : "";
        }

        static void Walk(string s, int i, int end, byte style, StringBuilder sb, List<byte> st)
        {
            while (i < end)
            {
                // "\*", "\`", "\~", "\\" are literal characters, never markers.
                if (s[i] == '\\' && i + 1 < end && IsEscapable(s[i + 1]))
                {
                    sb.Append(s[i + 1]);
                    st.Add(style);
                    i += 2;
                    continue;
                }
                bool hit = false;
                hit = TryTriple(s, ref i, end, style, sb, st);
                if (!hit) hit = Try(s, ref i, end, "**", Bold, style, sb, st);
                if (!hit) hit = Try(s, ref i, end, "~~", Strike, style, sb, st);
                if (!hit) hit = Try(s, ref i, end, "==", Hi, style, sb, st);
                if (!hit) hit = Try(s, ref i, end, "*", Italic, style, sb, st);
                if (!hit) hit = Try(s, ref i, end, "_", Italic, style, sb, st);
                if (!hit) hit = TryCode(s, ref i, end, style, sb, st);
                if (hit) continue;
                sb.Append(s[i]);
                st.Add(style);
                i++;
            }
        }

        // "***text***" is bold+italic; the pair must be a run of exactly three stars on
        // both ends, otherwise "**\u2026**" would swallow the outer pair and strand a '*'.
        static bool TryTriple(string s, ref int i, int end, byte style, StringBuilder sb, List<byte> st)
        {
            if (i + 6 > end) return false;
            if (s[i] != '*' || s[i + 1] != '*' || s[i + 2] != '*') return false;
            if (s[i + 3] == '*') return false;
            if (char.IsWhiteSpace(s[i + 3])) return false;
            for (int k = i + 3; k + 3 <= end; k++)
            {
                if (s[k] == '\\' && IsEscapable(s[k + 1])) { k++; continue; }
                if (s[k] != '*' || s[k + 1] != '*' || s[k + 2] != '*') continue;
                if (char.IsWhiteSpace(s[k - 1])) continue;
                if (k > i + 3 && s[k - 1] == '*') continue;
                if (k == i + 3) return false;
                Walk(s, i + 3, k, (byte)(style | Bold | Italic), sb, st);
                i = k + 3;
                return true;
            }
            return false;
        }

        static bool Try(string s, ref int i, int end, string d, byte flag, byte style, StringBuilder sb, List<byte> st)
        {
            int L = d.Length;
            if (i + L >= end) return false;
            for (int k = 0; k < L; k++) if (s[i + k] != d[k]) return false;
            bool code = flag == Code;
            // Emphasis follows CommonMark flanking: an opener is never followed by white
            // space and a closer never preceded by it, so "* item" and "a * b" stay text.
            if (!code && char.IsWhiteSpace(s[i + L])) return false;
            if (d == "_" && i > 0 && char.IsLetterOrDigit(s[i - 1]) &&
                s.IndexOf('_', i + L) >= 0 && !char.IsLetterOrDigit(s[i + L])) return false;
            int j = FindClose(s, i + L, end, d, !code);
            if (j < 0 || j <= i + L) return false;
            if (code)
            {
                // Code spans are verbatim: no nested markers, no escapes.
                byte cs = (byte)(style | Code);
                for (int k = i + L; k < j; k++) { sb.Append(s[k]); st.Add(cs); }
            }
            else Walk(s, i + L, j, (byte)(style | flag), sb, st);
            i = j + L;
            return true;
        }

        static bool TryCode(string s, ref int i, int end, byte style, StringBuilder sb, List<byte> st)
        {
            if (s[i] != (char)96) return false;
            int start = i;
            while (start < end && s[start] == (char)96) start++;
            int len = start - i;
            for (int j = start; j < end;)
            {
                if (s[j] != (char)96) { j++; continue; }
                int k = j;
                while (k < end && s[k] == (char)96) k++;
                if (k - j == len && j > start)
                {
                    int a = start, b = j;
                    if (len > 1 && b - a > 2 && s[a] == ' ' && s[b - 1] == ' ') { a++; b--; }
                    for (; a < b; a++) { sb.Append(s[a]); st.Add((byte)(style | Code)); }
                    i = k;
                    return true;
                }
                j = k;
            }
            // Consume the entire unmatched run literally, not an interior suffix.
            while (i < start) { sb.Append(s[i++]); st.Add(style); }
            return true;
        }

        static bool IsEscapable(char c) { return c == '\\' || c == '*' || c == '`' || c == '~' || c == '=' || c == '_'; }

        static int FindClose(string s, int from, int end, string d, bool escapes)
        {
            int L = d.Length;
            for (int k = from; k + L <= end; k++)
            {
                if (escapes && s[k] == '\\' && k + 1 < end && IsEscapable(s[k + 1])) { k++; continue; }
                if (s[k] != d[0]) continue;
                if (escapes && char.IsWhiteSpace(s[k - 1])) continue;
                if (L == 1 && k + 1 < end && s[k + 1] == d[0] && d[0] == '*') { k++; continue; }
                bool ok = true;
                for (int q = 1; q < L; q++) if (s[k + q] != d[q]) { ok = false; break; }
                if (ok) return k;
            }
            return -1;
        }

        internal static string Serialize(string text, List<byte> styles, List<string> refs)
        {
            if (text.Length == 0) return "";
            var sb = new StringBuilder(text.Length + 16);
            bool[] fence = FenceMask(text);
            int i = 0, k = 0;
            while (i < text.Length)
            {
                char ch = text[i];
                if (fence[i] && ch != Mark)
                {
                    if (i >= styles.Count || (styles[i] & Pic) == 0) sb.Append(ch);
                    i++;
                    continue;
                }
                if (ch == Mark)
                {
                    bool hasPic = i > 0 && i - 1 < styles.Count && (styles[i - 1] & Pic) != 0;
                    if (hasPic && refs != null && k < refs.Count && !string.IsNullOrEmpty(refs[k]))
                    {
                            sb.Append("![").Append(Media.RefAlt(refs[k])).Append("](").Append(Media.RefPath(refs[k])).Append(')');
                    }
                    k++;
                    i++;
                    continue;
                }
                byte st = i < styles.Count ? styles[i] : (byte)0;
                if ((st & Pic) != 0) { i++; continue; }
                int j = i + 1;
                while (j < text.Length && text[j] != Mark && !fence[j] &&
                       (j >= styles.Count ? (byte)0 : styles[j]) == st) j++;
                // Run edges at a line start/end (or text start/end) border white space, so a
                // lone '*' there cannot pair with markers of a neighbouring run.
                bool open = i == 0 || text[i - 1] == '\n';
                bool close = j >= text.Length || text[j] == '\n';
                sb.Append(Wrap(text.Substring(i, j - i), st, open, close));
                i = j;
            }
            return sb.ToString();
        }

        // text with each styled run wrapped in its markers again and the plain characters
        // left exactly as they are: the code a ``` block made from styled lines holds, so
        // "__init__" read as _init_ in italics comes back whole.
        internal static string Source(string text, List<byte> styles)
        {
            var sb = new StringBuilder(text.Length + 16);
            int i = 0;
            while (i < text.Length)
            {
                byte st = i < styles.Count ? (byte)(styles[i] & ~Pic) : (byte)0;
                int j = i + 1;
                if (text[i] != '\n')
                    while (j < text.Length && text[j] != '\n' && (j < styles.Count ? (byte)(styles[j] & ~Pic) : (byte)0) == st) j++;
                string s = text.Substring(i, j - i);
                if (st != 0 && s != "\n")
                {
                    if ((st & Code) != 0) s = "`" + s + "`";
                    if ((st & Italic) != 0)
                    {
                        bool under = (i > 0 && text[i - 1] == '_') || (j < text.Length && text[j] == '_');
                        s = under ? "_" + s + "_" : "*" + s + "*";
                    }
                    if ((st & Strike) != 0) s = "~~" + s + "~~";
                    if ((st & Hi) != 0) s = "==" + s + "==";
                    if ((st & Bold) != 0) s = "**" + s + "**";
                }
                sb.Append(s);
                i = j;
            }
            return sb.ToString();
        }

        static readonly Regex ImgRef =new Regex(@"!\[(?<alt>[^\]]*)\]\(\s*([^)]*?)\s*\)", RegexOptions.Compiled);

        internal static MatchCollection ImageRefs(string text) { return ImgRef.Matches(text); }

        // Backslash-escapes characters that would otherwise be read back as markers.
        // '\' is escaped only where it could pair with what follows; '~' only where it
        // could form "~~" (next to another '~' or at a run edge beside another run).
        static string Escape(string s, bool open, bool close)
        {
            StringBuilder sb = null;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                bool esc;
                if (c == '`') esc = true;
                else if (c == '*')
                    // A lone star between spaces ("* item", "a * b") can never open or
                    // close emphasis, so it stays readable as written.
                    esc = !((i == 0 ? open : char.IsWhiteSpace(s[i - 1])) &&
                            (i + 1 >= s.Length ? close : char.IsWhiteSpace(s[i + 1])));
                else if (c == '\\') esc = i + 1 >= s.Length || IsEscapable(s[i + 1]);
                else if (c == '_') esc = true;
                else if (c == '~' || c == '=')
                    esc = i == 0 || i + 1 >= s.Length || s[i - 1] == c || s[i + 1] == c;
                else esc = false;
                if (esc && sb == null) sb = new StringBuilder(s, 0, i, s.Length + 8);
                if (sb == null) continue;
                if (esc) sb.Append('\\');
                sb.Append(c);
            }
            return sb == null ? s : sb.ToString();
        }

        static string Wrap(string s, byte st, bool open, bool close)
        {
            if (st == 0) return Escape(s, open, close);
            // A styled run may contain line breaks (Enter at the end of a styled line
            // inherits its flags); wrap each line on its own so the markers never
            // swallow a newline.
            int br = s.IndexOf('\n');
            if (br >= 0)
            {
                var sb = new StringBuilder(s.Length + 8);
                int from = 0;
                while (true)
                {
                    int at = s.IndexOf('\n', from);
                    if (at < 0) { sb.Append(Wrap(s.Substring(from), st, from == 0 ? open : true, close)); break; }
                    sb.Append(Wrap(s.Substring(from, at - from), st, from == 0 ? open : true, true)).Append('\n');
                    from = at + 1;
                }
                return sb.ToString();
            }
            if ((st & Code) == 0) s = Escape(s, false, false);
            int a = 0, b = s.Length;
            while (a < b && char.IsWhiteSpace(s[a])) a++;
            while (b > a && char.IsWhiteSpace(s[b - 1])) b--;
            if (a == b) return s;
            string core = s.Substring(a, b - a);
            if ((st & Code) != 0)
            {
                int longest = 0, run = 0;
                foreach (char c in core) { run = c == (char)96 ? run + 1 : 0; longest = Math.Max(run, longest); }
                string ticks = new string((char)96, longest + 1);
                core = longest == 0 ? ticks + core + ticks : ticks + " " + core + " " + ticks;
            }
            if ((st & Italic) != 0) core = "_" + core + "_";
            if ((st & Strike) != 0) core = "~~" + core + "~~";
            if ((st & Hi) != 0) core = "==" + core + "==";
            if ((st & Bold) != 0) core = "**" + core + "**";
            return s.Substring(0, a) + core + s.Substring(b);
        }

        static readonly Regex BlockPrefix = new Regex(@"^\s*(#{1,6}\s+|>\s?|[-*+]\s+\[[ xX]\]\s+|[-*+]\s+|\d+[.)]\s+)", RegexOptions.Compiled);

        // Plain text of a line without its block marker ("# ", "- [ ] ", "> ", "1. ").
        internal static string StripBlock(string line)
        {
            var m = BlockPrefix.Match(line);
            return m.Success ? line.Substring(m.Length) : line;
        }

        // Second non-empty line of a note, for the sidebar preview.
        internal static string Preview(string md)
        {
            var d = Parse(md);
            var lines = d.Text.Split('\n');
            bool first = true;
            for (int i = 0; i < lines.Length; i++)
            {
                string t = StripBlock(lines[i].Replace(Mark.ToString(), "")).Trim();
                if (t.Length == 0 || t.StartsWith("```") || t.StartsWith("![")) continue;
                if (first) { first = false; continue; }
                return t.Length > 80 ? t.Substring(0, 80) : t;
            }
            return "";
        }

        internal static string Title(string md)
        {
            var d = Parse(md);
            var lines = d.Text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string t = StripBlock(lines[i]).Trim();
                if (t.Length == 0 || t.StartsWith("```")) continue;
                return t.Length > 40 ? t.Substring(0, 40) + "\u2026" : t;
            }
            return "Untitled";
        }
    }
}
