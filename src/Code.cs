using System;
using System.Collections.Generic;

namespace Sharp
{
    // Syntax colours for fenced code blocks. One small scanner serves every language:
    // a language is a list of keywords and types plus a few switches (its comment
    // markers, which quotes make strings, whether $name is a variable...). It tells
    // keywords, types, strings, comments, numbers and function names apart, one line at
    // a time; it never parses.
    static class Code
    {
        internal const byte Plain = 0, Keyword = 1, Type = 2, Str = 3, Comment = 4, Number = 5, Func = 6, Removed = 7;

        // What the next line starts inside of: a comment or a string that runs on, or an
        // HTML tag whose attributes go over several lines.
        internal const int Normal = 0, InBlock = 1, InTriple2 = 2, InTriple1 = 3, InBacktick = 4, InTag = 5;

        internal sealed class Lang
        {
            internal HashSet<string> Words, Types;
            internal string Line1, Line2;           // line comment markers
            internal string Open, Close;            // block comment markers
            internal string Quotes = "\"'";         // quotes that make one-line strings
            internal bool Escapes = true;           // a backslash escapes the next character
            internal bool NoCase;                   // keywords in any case (SQL, PowerShell)
            internal bool Triple;                   // """ and ''' strings run over lines
            internal bool Backtick;                 // `...` strings run over lines
            internal bool Dollar;                   // $name is a variable
            internal bool Percent;                  // %name% is a variable (batch files)
            internal bool Hash;                     // #include, #region: a directive
            internal bool At;                       // @decorator, @media
            internal bool CapTypes;                 // a name that starts with a capital is a type
            internal bool Keys;                     // "key": and key: / key = are keys
            internal bool Sections;                 // [section] lines (INI, TOML)
            internal bool Css;                      // property: value, #hex colours
            internal bool Dash;                     // names may hold '-' (CSS, Get-Item, -eq)
            internal bool Markup;                   // <tag attr="value"> (HTML, XML)
            internal bool Diff;                     // + and - lines
            internal bool Lifetimes;                // 'a is a lifetime, not a string (Rust)
            internal bool HashSpace;                // # starts a comment only after white space
            internal bool CommentAtStart;           // comments only at the start of a line
            internal bool QuoteAfterSpace;          // a quote inside a word is an apostrophe
            internal bool LeadOnly;                 // keywords only as a line's first word
            internal bool ColonBlocks;              // a line ending in ':' opens a block (Python, YAML)
        }

        static Dictionary<string, Lang> langs;

        // The language a fence's info word names ("py", "csharp"...); null for none, for
        // plain text, and for a word that names no language. A language Sharp does not
        // know still gets strings, numbers and comments.
        internal static Lang Find(string info)
        {
            if (string.IsNullOrEmpty(info)) return null;
            if (langs == null) langs = Build();
            Lang l;
            if (langs.TryGetValue(info, out l)) return l;
            return Plaintext.Contains(info) ? null : Generic;
        }

        static readonly HashSet<string> Plaintext = Set("text txt plain plaintext output log console none nohighlight md markdown", false);

        static Lang generic;
        static Lang Generic
        {
            get
            {
                if (generic == null)
                    generic = new Lang
                    {
                        Words = Set("if else elif for while do return function func fn def class struct import from export let var const val new try catch finally throw switch case break continue and or not in is match use module package public private static", false),
                        Types = Set("true false null nil none None True False self this", false),
                        Line1 = "//", Line2 = "#", HashSpace = true, Open = "/*", Close = "*/", CapTypes = true
                    };
                return generic;
            }
        }

        static HashSet<string> Set(string words, bool noCase)
        {
            var s = new HashSet<string>(StringComparer.Ordinal);
            foreach (var w in words.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)) s.Add(noCase ? w.ToLowerInvariant() : w);
            return s;
        }

        static void Add(Dictionary<string, Lang> d, string names, Lang l)
        {
            foreach (var n in names.Split(' ')) d[n] = l;
        }

        static Dictionary<string, Lang> Build()
        {
            var d = new Dictionary<string, Lang>(StringComparer.Ordinal);
            const string cKw = "auto break case const continue default do else enum extern for goto if inline register restrict return sizeof static struct switch typedef union volatile while";
            const string cTy = "char double float int long short signed unsigned void bool _Bool size_t ssize_t int8_t int16_t int32_t int64_t uint8_t uint16_t uint32_t uint64_t FILE true false NULL";
            Add(d, "c h", new Lang { Words = Set(cKw, false), Types = Set(cTy, false), Line1 = "//", Open = "/*", Close = "*/", Hash = true });
            Add(d, "cpp c++ cc cxx hpp hh hxx", new Lang
            {
                Words = Set(cKw + " alignas alignof and asm catch class concept constexpr consteval constinit const_cast co_await co_return co_yield decltype delete dynamic_cast explicit export final friend mutable namespace new noexcept not operator or override private protected public reinterpret_cast requires static_assert static_cast template this thread_local throw try typeid typename using virtual xor", false),
                Types = Set(cTy + " wchar_t char8_t char16_t char32_t nullptr std string vector map", false),
                Line1 = "//", Open = "/*", Close = "*/", Hash = true, CapTypes = true
            });
            Add(d, "cs csharp c# cake", new Lang
            {
                Words = Set("abstract as async await base break case catch checked class const continue default delegate do else enum event explicit extern finally fixed for foreach get goto if implicit in init interface internal is lock namespace new operator out override params partial private protected public readonly record ref required return sealed set sizeof stackalloc static struct switch this throw try typeof unchecked unsafe using var virtual volatile when where while with yield", false),
                Types = Set("bool byte char decimal double dynamic float int long nint nuint object sbyte short string uint ulong ushort void true false null value", false),
                Line1 = "//", Open = "/*", Close = "*/", Hash = true, CapTypes = true
            });
            Add(d, "java", new Lang
            {
                Words = Set("abstract assert break case catch class const continue default do else enum extends final finally for goto if implements import instanceof interface native new package permits private protected public record return sealed static strictfp super switch synchronized this throw throws transient try var volatile while yield", false),
                Types = Set("boolean byte char double float int long short void true false null", false),
                Line1 = "//", Open = "/*", Close = "*/", At = true, CapTypes = true
            });
            Add(d, "kt kotlin kts", new Lang
            {
                Words = Set("abstract actual annotation as break by catch class companion const constructor continue crossinline data do else enum expect external final finally for fun get if import in infix init inline inner interface internal is lateinit noinline object open operator out override package private protected public reified return sealed set super suspend tailrec this throw try typealias val var vararg when where while", false),
                Types = Set("Any Boolean Byte Char Double Float Int Long Nothing Short String Unit true false null", false),
                Line1 = "//", Open = "/*", Close = "*/", At = true, CapTypes = true, Triple = true
            });
            Add(d, "swift", new Lang
            {
                Words = Set("actor any as associatedtype async await break case catch class continue convenience default defer deinit do dynamic else enum extension fallthrough fileprivate final for func guard if import in indirect init inout internal is lazy let mutating nonisolated open operator override private protocol public repeat required rethrows return self Self some static struct subscript super switch throw throws try typealias unowned var weak where while", false),
                Types = Set("Bool Character Double Float Int String Void true false nil", false),
                Line1 = "//", Open = "/*", Close = "*/", At = true, CapTypes = true, Triple = true
            });
            const string jsKw = "as async await break case catch class const continue debugger default delete do else export extends finally for from function get if import in instanceof let new of return set static super switch this throw try typeof var void while with yield";
            const string jsTy = "true false null undefined NaN Infinity";
            Add(d, "js javascript jsx mjs cjs node", new Lang { Words = Set(jsKw, false), Types = Set(jsTy, false), Line1 = "//", Open = "/*", Close = "*/", Backtick = true, At = true, CapTypes = true });
            Add(d, "ts typescript tsx mts cts", new Lang
            {
                Words = Set(jsKw + " abstract asserts declare enum implements infer interface is keyof module namespace override private protected public readonly satisfies type", false),
                Types = Set(jsTy + " any bigint boolean never number object string symbol unknown", false),
                Line1 = "//", Open = "/*", Close = "*/", Backtick = true, At = true, CapTypes = true
            });
            Add(d, "go golang", new Lang
            {
                Words = Set("break case chan const continue default defer else fallthrough for func go goto if import interface map package range return select struct switch type var", false),
                Types = Set("any bool byte complex64 complex128 error float32 float64 int int8 int16 int32 int64 rune string uint uint8 uint16 uint32 uint64 uintptr true false nil iota", false),
                Line1 = "//", Open = "/*", Close = "*/", Backtick = true, CapTypes = true
            });
            Add(d, "rs rust", new Lang
            {
                Words = Set("as async await break const continue crate dyn else enum extern fn for if impl in let loop match mod move mut pub ref return self Self static struct super trait type union unsafe use where while", false),
                Types = Set("bool char f32 f64 i8 i16 i32 i64 i128 isize str u8 u16 u32 u64 u128 usize String Vec Option Result Box Some None Ok Err true false", false),
                Line1 = "//", Open = "/*", Close = "*/", Hash = true, CapTypes = true, Lifetimes = true
            });
            Add(d, "py python python3 py3 gyp pyi", new Lang
            {
                Words = Set("and as assert async await break case class continue def del elif else except finally for from global if import in is lambda match nonlocal not or pass raise return try while with yield", false),
                Types = Set("True False None self cls int str float bool list dict set tuple bytes object", false),
                Line1 = "#", Triple = true, At = true, CapTypes = true, ColonBlocks = true
            });
            Add(d, "rb ruby", new Lang
            {
                Words = Set("BEGIN END alias and begin break case class def defined do else elsif end ensure for if in module next not or redo rescue retry return super then undef unless until when while yield require require_relative attr_accessor attr_reader attr_writer private protected public", false),
                Types = Set("true false nil self", false),
                Line1 = "#", At = true, CapTypes = true
            });
            Add(d, "php", new Lang
            {
                Words = Set("abstract and array as break callable case catch class clone const continue declare default do echo else elseif empty enddeclare endfor endforeach endif endswitch endwhile enum extends final finally fn for foreach function global goto if implements include include_once instanceof insteadof interface isset list match namespace new or print private protected public readonly require require_once return static switch throw trait try unset use var while xor yield", true),
                Types = Set("true false null int float string bool array object void mixed self parent", true),
                NoCase = true, Line1 = "//", Line2 = "#", Open = "/*", Close = "*/", Dollar = true
            });
            Add(d, "sh bash shell zsh ksh shellscript", new Lang
            {
                Words = Set("if then else elif fi case esac for select while until do done in function time return exit break continue local export readonly declare unset shift source alias echo cd set eval exec trap test read printf sudo", false),
                Types = Set("true false", false),
                Line1 = "#", HashSpace = true, Dollar = true
            });
            Add(d, "ps1 powershell pwsh ps psm1", new Lang
            {
                Words = Set("begin break catch class continue data do dynamicparam else elseif end enum exit filter finally for foreach function if in param process return switch throw trap try until using while eq ne gt ge lt le like notlike match notmatch contains notcontains and or not is isnot replace split join", true),
                Types = Set("", true),
                NoCase = true, Line1 = "#", HashSpace = true, Open = "<#", Close = "#>", Dollar = true, Dash = true, Escapes = false
            });
            Add(d, "bat cmd batch", new Lang
            {
                Words = Set("call cd choice cls copy defined del do echo else endlocal equ errorlevel exist exit for geq goto gtr if in leq lss mkdir move neq not off on pause popd pushd rd ren set setlocal shift start title type", true),
                Types = Set("", true),
                NoCase = true, Line1 = "rem", Line2 = "::", CommentAtStart = true, Percent = true, Escapes = false, Quotes = "\""
            });
            Add(d, "sql mysql postgres postgresql psql sqlite tsql plsql mssql", new Lang
            {
                Words = Set("add all alter and as asc begin between by cascade case check column commit constraint create cross database declare default delete desc distinct drop else end exec exists fetch foreign from full function grant group having if in index inner insert into is join key left like limit merge not null offset on or order outer over partition primary procedure references replace return returns revoke right rollback rows schema select set table then top transaction trigger truncate union unique update use values view when where with", true),
                Types = Set("bigint binary bit blob bool boolean char date datetime decimal double float int integer json money nchar numeric nvarchar real serial smallint text time timestamp tinyint uuid varchar true false avg count max min sum coalesce", true),
                NoCase = true, Line1 = "--", Open = "/*", Close = "*/", Escapes = false, Quotes = "'\"`"
            });
            Add(d, "json jsonc json5", new Lang { Words = Set("", false), Types = Set("true false null", false), Line1 = "//", Open = "/*", Close = "*/", Keys = true });
            Add(d, "yaml yml", new Lang
            {
                Words = Set("", false), Types = Set("true false null yes no on off True False Null", false),
                Line1 = "#", HashSpace = true, Keys = true, QuoteAfterSpace = true, ColonBlocks = true
            });
            Add(d, "toml", new Lang { Words = Set("", false), Types = Set("true false", false), Line1 = "#", HashSpace = true, Keys = true, Sections = true });
            Add(d, "ini cfg conf properties editorconfig gitconfig", new Lang
            {
                Words = Set("", false), Types = Set("true false yes no on off", false),
                Line1 = "#", Line2 = ";", CommentAtStart = true, Keys = true, Sections = true, Escapes = false, QuoteAfterSpace = true
            });
            var css = new Lang { Words = Set("important", false), Types = Set("", false), Open = "/*", Close = "*/", At = true, Css = true, Dash = true };
            Add(d, "css", css);
            Add(d, "scss sass less", new Lang { Words = css.Words, Types = css.Types, Line1 = "//", Open = "/*", Close = "*/", At = true, Css = true, Dash = true, Dollar = true });
            Add(d, "html htm xml xhtml svg xaml xsl xslt plist vue svelte csproj props targets resx", new Lang
            {
                Words = Set("", false), Types = Set("", false), Open = "<!--", Close = "-->", Markup = true, Quotes = ""
            });
            Add(d, "lua", new Lang
            {
                Words = Set("and break do else elseif end for function goto if in local not or repeat return then until while", false),
                Types = Set("true false nil self", false),
                Line1 = "--", Open = "--[[", Close = "]]"
            });
            Add(d, "dockerfile docker", new Lang
            {
                Words = Set("from run cmd label expose env add copy entrypoint volume user workdir arg onbuild stopsignal healthcheck shell as maintainer", true),
                Types = Set("", true),
                NoCase = true, LeadOnly = true, Line1 = "#", CommentAtStart = true, Dollar = true
            });
            Add(d, "diff patch", new Lang { Words = Set("", false), Types = Set("", false), Diff = true });
            return d;
        }

        // Runs the scanner over whole lines [from, to) without colouring anything, for the
        // state a later line starts in. to is a line start (or the text's end).
        internal static int Skip(Lang L, string t, int from, int to, int state)
        {
            int ls = from;
            while (ls < to)
            {
                int le = t.IndexOf('\n', ls, to - ls);
                if (le < 0) le = to;
                state = Line(L, t, ls, le, state, null);
                ls = le + 1;
            }
            return state;
        }

        static void Mark(byte[] kinds, int from, int a, int b, byte k)
        {
            if (kinds == null) return;
            for (int i = Math.Max(a, from); i < b && i - from < kinds.Length; i++) kinds[i - from] = k;
        }

        static bool IsWordStart(char c) { return char.IsLetter(c) || c == '_'; }
        static bool IsWord(char c) { return char.IsLetterOrDigit(c) || c == '_'; }

        static bool At(string t, int i, int to, string s, bool noCase)
        {
            if (s == null || i + s.Length > to) return false;
            return string.Compare(t, i, s, 0, s.Length, noCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) == 0;
        }

        // The index just past the first `close` at or after i, skipping backslash escapes;
        // -1 when the line ends first.
        static int CloseAt(string t, int i, int to, string close, bool escapes)
        {
            while (i < to)
            {
                if (escapes && t[i] == '\\') { i += 2; continue; }
                if (At(t, i, to, close, false)) return i + close.Length;
                i++;
            }
            return -1;
        }

        static bool LineComment(Lang L, string t, int from, int i, int to, string m, bool lineStart)
        {
            if (m == null || !At(t, i, to, m, L.NoCase)) return false;
            if (L.CommentAtStart && !lineStart) return false;
            if (char.IsLetter(m[m.Length - 1]) && i + m.Length < to && IsWord(t[i + m.Length])) return false;
            if (L.HashSpace && m[0] == '#' && i > from && t[i - 1] != ' ' && t[i - 1] != '\t') return false;
            return true;
        }

        // Colours one line t[from, to) (no line break) that starts in `state`; kinds may be
        // null to follow the state alone. Returns the state the next line starts in.
        internal static int Line(Lang L, string t, int from, int to, int state, byte[] kinds)
        {
            if (L.Diff) { DiffLine(t, from, to, kinds); return Normal; }
            int i = from;
            if (state == InTag)
            {
                i = TagRest(t, i, to, kinds, from);
                if (i < 0) return InTag;
            }
            else if (state != Normal)
            {
                string close = state == InBlock ? L.Close : state == InTriple2 ? "\"\"\"" : state == InTriple1 ? "'''" : "`";
                int end = CloseAt(t, i, to, close, state != InBlock && L.Escapes);
                byte k = state == InBlock ? Comment : Str;
                if (end < 0) { Mark(kinds, from, i, to, k); return state; }
                Mark(kinds, from, i, end, k);
                i = end;
            }
            bool lineStart = i == from;
            while (i < to)
            {
                char c = t[i];
                if (c == ' ' || c == '\t') { i++; continue; }
                if (L.Open != null && At(t, i, to, L.Open, false))
                {
                    int end = CloseAt(t, i + L.Open.Length, to, L.Close, false);
                    if (end < 0) { Mark(kinds, from, i, to, Comment); return InBlock; }
                    Mark(kinds, from, i, end, Comment);
                    i = end; lineStart = false; continue;
                }
                if (LineComment(L, t, from, i, to, L.Line1, lineStart) || LineComment(L, t, from, i, to, L.Line2, lineStart))
                {
                    Mark(kinds, from, i, to, Comment);
                    return Normal;
                }
                if (L.Markup)
                {
                    i = MarkupText(t, i, to, kinds, from);
                    if (i < 0) return InTag;
                    continue;
                }
                if (L.CommentAtStart && lineStart && c == '@') { i++; continue; }   // @rem, @echo off
                if (L.Triple && (c == '"' || c == '\'') && i + 2 < to && t[i + 1] == c && t[i + 2] == c)
                {
                    int end = CloseAt(t, i + 3, to, new string(c, 3), L.Escapes);
                    if (end < 0) { Mark(kinds, from, i, to, Str); return c == '"' ? InTriple2 : InTriple1; }
                    Mark(kinds, from, i, end, Str);
                    i = end; lineStart = false; continue;
                }
                if (L.Backtick && c == '`')
                {
                    int end = CloseAt(t, i + 1, to, "`", L.Escapes);
                    if (end < 0) { Mark(kinds, from, i, to, Str); return InBacktick; }
                    Mark(kinds, from, i, end, Str);
                    i = end; lineStart = false; continue;
                }
                if (L.Lifetimes && c == '\'' && !CharLiteral(t, i, to))
                {
                    int j = i + 1;
                    while (j < to && IsWord(t[j])) j++;
                    Mark(kinds, from, i, j, Type);
                    i = j; lineStart = false; continue;
                }
                if (L.Quotes.IndexOf(c) >= 0 && !(L.QuoteAfterSpace && i > from && IsWord(t[i - 1])))
                {
                    int end = CloseAt(t, i + 1, to, c.ToString(), L.Escapes);
                    if (end < 0) end = to;
                    Mark(kinds, from, i, end, L.Keys && KeyAfter(t, end, to, false) ? Type : Str);
                    i = end; lineStart = false; continue;
                }
                if (L.Dollar && c == '$' && i + 1 < to)
                {
                    int j = i + 1;
                    char n = t[j];
                    if (n == '{') { int e = t.IndexOf('}', j, to - j); j = e < 0 ? to : e + 1; }
                    else if (IsWordStart(n))
                    {
                        // $env:Path in PowerShell
                        while (j < to && (IsWord(t[j]) || (L.Dash && t[j] == ':' && j + 1 < to && IsWordStart(t[j + 1])))) j++;
                    }
                    else if (char.IsDigit(n) || "@#?$!*-".IndexOf(n) >= 0) j++;
                    if (j > i + 1)
                    {
                        Mark(kinds, from, i, j, Func);
                        i = j; lineStart = false; continue;
                    }
                }
                if (L.Percent && c == '%' && i + 1 < to)
                {
                    // %1, %~dp0, %%i (a for loop's variable), %NAME%
                    int j = i + 1;
                    char n = t[j];
                    if (n == '%') j = i + 2 < to && char.IsLetter(t[i + 2]) ? i + 3 : i + 1;
                    else if (char.IsDigit(n) || n == '~' || n == '*') { j++; while (j < to && IsWord(t[j])) j++; }
                    else
                    {
                        int e = t.IndexOf('%', j, to - j);
                        if (e > j && t.IndexOf(' ', j, e - j) < 0) j = e + 1;
                    }
                    if (j > i + 1)
                    {
                        Mark(kinds, from, i, j, Func);
                        i = j; lineStart = false; continue;
                    }
                }
                if ((L.Hash && c == '#' && lineStart) || (L.At && c == '@'))
                {
                    int j = i + 1;
                    if (c == '#' && j < to && (t[j] == '[' || t[j] == '!'))
                    {
                        // Rust attributes: #[derive(...)]
                        int e = t.IndexOf(']', j, to - j);
                        j = e < 0 ? to : e + 1;
                    }
                    else while (j < to && (IsWord(t[j]) || (L.Dash && t[j] == '-'))) j++;
                    if (j > i + 1)
                    {
                        Mark(kinds, from, i, j, c == '#' || L.Css ? Keyword : Func);
                        if (c == '#' && (At(t, i, j, "#include", false) || At(t, i, j, "#import", false)))
                        {
                            // #include <stdio.h>: the header name reads as a string.
                            int a = j;
                            while (a < to && (t[a] == ' ' || t[a] == '\t')) a++;
                            int e = a < to && t[a] == '<' ? t.IndexOf('>', a, to - a) : -1;
                            if (e > a) { Mark(kinds, from, a, e + 1, Str); j = e + 1; }
                        }
                        i = j; lineStart = false; continue;
                    }
                }
                if (L.Sections && lineStart && c == '[')
                {
                    int e = t.IndexOf(']', i, to - i);
                    if (e > i)
                    {
                        Mark(kinds, from, i, e + 1, Keyword);
                        i = e + 1; lineStart = false; continue;
                    }
                }
                if (L.Css && c == '#')
                {
                    int j = i + 1;
                    while (j < to && Uri.IsHexDigit(t[j])) j++;
                    int n = j - i - 1;
                    if ((n == 3 || n == 4 || n == 6 || n == 8) && (j >= to || !IsWord(t[j])))
                    {
                        Mark(kinds, from, i, j, Number);
                        i = j; lineStart = false; continue;
                    }
                }
                if (char.IsDigit(c) || (c == '.' && i + 1 < to && char.IsDigit(t[i + 1])))
                {
                    int j = NumberEnd(t, i, to, L.Css);
                    Mark(kinds, from, i, j, Number);
                    i = j; lineStart = false; continue;
                }
                if (L.Dash && c == '-' && i + 1 < to && char.IsLetter(t[i + 1]) && (i == from || !IsWord(t[i - 1])) && !L.Css)
                {
                    // PowerShell operators and parameters: -eq, -Path.
                    int j = i + 1;
                    while (j < to && IsWord(t[j])) j++;
                    string w = t.Substring(i + 1, j - i - 1);
                    Mark(kinds, from, i, j, L.Words.Contains(L.NoCase ? w.ToLowerInvariant() : w) ? Keyword : Type);
                    i = j; lineStart = false; continue;
                }
                if (IsWordStart(c))
                {
                    int j = i + 1;
                    while (j < to && (IsWord(t[j]) ||
                           ((L.Dash || L.Keys) && t[j] == '-' && j + 1 < to && IsWordStart(t[j + 1])) ||
                           (L.Keys && t[j] == '.' && j + 1 < to && IsWord(t[j + 1]))))
                        j++;
                    Mark(kinds, from, i, j, WordKind(L, t, i, j, to, lineStart));
                    i = j; lineStart = false; continue;
                }
                // A YAML list item keeps its first key a key: "- name: value".
                if (!(L.Keys && lineStart && c == '-')) lineStart = false;
                i++;
            }
            return Normal;
        }

        static byte WordKind(Lang L, string t, int i, int j, int to, bool lineStart)
        {
            string w = t.Substring(i, j - i);
            string key = L.NoCase ? w.ToLowerInvariant() : w;
            if (L.Words.Contains(key) && (!L.LeadOnly || lineStart)) return Keyword;
            if (L.Types.Contains(key)) return Type;
            if (L.Keys && lineStart && KeyAfter(t, j, to, true)) return Type;
            // A property, not a selector: "color:" but not "a:hover {".
            if (L.Css && j < to && t[j] == ':' && t.IndexOf('{', i, to - i) < 0) return Type;
            if (L.Keys || L.Css) return Plain;
            if (j < to && t[j] == '(') return Func;
            if (L.Dash && w.IndexOf('-') > 0) return Func;       // Get-ChildItem
            if (L.CapTypes && char.IsUpper(w[0])) return Type;
            return Plain;
        }

        // A ':' or '=' at j, white space aside: what ends at j is a key. A bare word needs
        // white space or the line's end after its ':' ("key: value", not "http://").
        static bool KeyAfter(string t, int j, int to, bool word)
        {
            while (j < to && (t[j] == ' ' || t[j] == '\t')) j++;
            if (j >= to) return false;
            if (t[j] == '=') return word;
            if (t[j] != ':') return false;
            return !word || j + 1 >= to || t[j + 1] == ' ' || t[j + 1] == '\t';
        }

        // 'x', '\n', '\u{1F600}': a char literal. Anything else after a quote is a lifetime.
        static bool CharLiteral(string t, int i, int to)
        {
            if (i + 2 < to && t[i + 1] != '\\' && t[i + 2] == '\'') return true;
            if (i + 1 < to && t[i + 1] == '\\')
            {
                int e = t.IndexOf('\'', i + 2, Math.Min(12, to - i - 2));
                return e > 0;
            }
            return false;
        }

        static int NumberEnd(string t, int i, int to, bool css)
        {
            int j = i;
            bool hex = t[j] == '0' && j + 1 < to && (t[j + 1] == 'x' || t[j + 1] == 'X');
            if (hex) j += 2;
            while (j < to)
            {
                char c = t[j];
                if (IsWord(c)) { j++; continue; }
                if (c == '.' && j + 1 < to && char.IsDigit(t[j + 1])) { j++; continue; }
                if (!hex && (c == '+' || c == '-') && (t[j - 1] == 'e' || t[j - 1] == 'E') && j + 1 < to && char.IsDigit(t[j + 1])) { j++; continue; }
                break;
            }
            if (css && j < to && t[j] == '%') j++;
            return j;
        }

        // HTML or XML outside a tag: tags and entities are coloured, the text is left plain.
        // Returns where it stopped, or -1 when a tag runs on to the next line.
        static int MarkupText(string t, int i, int to, byte[] kinds, int from)
        {
            char c = t[i];
            if (c == '<')
            {
                int j = i + 1;
                if (j < to && (t[j] == '/' || t[j] == '!' || t[j] == '?')) j++;
                if (j < to && IsWordStart(t[j]))
                {
                    int e = j;
                    while (e < to && (IsWord(t[e]) || t[e] == '-' || t[e] == ':' || t[e] == '.')) e++;
                    Mark(kinds, from, j, e, Keyword);
                    return TagRest(t, e, to, kinds, from);
                }
                return i + 1;
            }
            if (c == '&')
            {
                int j = i + 1;
                while (j < to && j - i < 12 && (IsWord(t[j]) || t[j] == '#')) j++;
                if (j < to && t[j] == ';' && j > i + 1)
                {
                    Mark(kinds, from, i, j + 1, Number);
                    return j + 1;
                }
            }
            return i + 1;
        }

        // The attributes of a tag up to its '>': names as types, values as strings.
        static int TagRest(string t, int i, int to, byte[] kinds, int from)
        {
            while (i < to)
            {
                char c = t[i];
                if (c == '>') return i + 1;
                if (c == '"' || c == '\'')
                {
                    int end = CloseAt(t, i + 1, to, c.ToString(), false);
                    if (end < 0) end = to;
                    Mark(kinds, from, i, end, Str);
                    i = end;
                    continue;
                }
                if (IsWordStart(c))
                {
                    int j = i + 1;
                    while (j < to && (IsWord(t[j]) || t[j] == '-' || t[j] == ':' || t[j] == '.')) j++;
                    Mark(kinds, from, i, j, Type);
                    i = j;
                    continue;
                }
                i++;
            }
            return -1;
        }

        static void DiffLine(string t, int from, int to, byte[] kinds)
        {
            if (kinds == null || to <= from) return;
            byte k = Plain;
            if (At(t, from, to, "+++", false) || At(t, from, to, "---", false) ||
                At(t, from, to, "diff ", false) || At(t, from, to, "index ", false)) k = Comment;
            else if (t[from] == '+') k = Str;
            else if (t[from] == '-') k = Removed;
            else if (At(t, from, to, "@@", false)) k = Func;
            Mark(kinds, from, from, to, k);
        }
    }
}
