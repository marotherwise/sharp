using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Sharp
{
    // Right-to-left writing: Arabic first, and Hebrew, Persian, Urdu and the other
    // scripts of the same blocks with it. Which way a line runs, and the forgiving
    // form search matches Arabic in.
    static class Bidi
    {
        // Hebrew, Arabic, Syriac, Thaana, NKo, Samaritan and the Arabic supplements,
        // plus the Hebrew and Arabic presentation forms. U+FEFF (Md.Mark) is left out.
        internal static bool IsRtl(char c)
        {
            return (c >= '֐' && c <= 'ࣿ') || (c >= 'יִ' && c <= '﷿') || (c >= 'ﹰ' && c <= 'ﻼ');
        }

        // A letter of a left-to-right script: Latin, Greek, Cyrillic, CJK and so on.
        internal static bool IsLtrLetter(char c) { return char.IsLetter(c) && !IsRtl(c); }

        // The block marker at a line start (# , - , - [x] , 1. , > ): its letters, like
        // the x of a done task, never decide the line's direction.
        static readonly Regex MarkerRe = new Regex(@"^[ \t]*(#{1,6}[ \t]+|>[ \t]?|[-*+][ \t]+\[[ xX]\][ \t]+|[-*+][ \t]+|\d{1,9}[.)][ \t]+)?", RegexOptions.Compiled);

        // The direction of t[ls, le), from its first letter after the block marker, as
        // browsers do for dir="auto": 1 right to left, -1 left to right, 0 no letters.
        internal static int LineDir(string t, int ls, int le)
        {
            int k = ls + MarkerRe.Match(t, ls, le - ls).Length;
            for (; k < le; k++)
            {
                char c = t[k];
                if (char.IsLetter(c)) return IsRtl(c) ? 1 : -1;
            }
            return 0;
        }

        internal static bool StartsRtl(string s) { return s != null && LineDir(s, 0, s.Length) > 0; }

        internal static bool HasRtl(string t, int a, int b)
        {
            for (int i = a; i < b && i < t.Length; i++) if (IsRtl(t[i])) return true;
            return false;
        }

        // The text as search compares it: lower case, Arabic short vowels, Quran marks,
        // Hebrew points and the tatweel dropped, and the letters people write either way
        // made one: the alef forms, alef maqsura and yeh, teh marbuta and heh, the
        // Persian yeh and keheh, and Arabic-Indic digits as 0-9. When `at` is given,
        // at[k] is the index in s that folded character k came from.
        internal static string Fold(string s, List<int> at)
        {
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == 'ـ' || (IsRtl(c) && CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)) continue;
                sb.Append(Same(c));
                if (at != null) at.Add(i);
            }
            return sb.ToString();
        }

        static char Same(char c)
        {
            switch (c)
            {
                case 'آ': case 'أ': case 'إ': case 'ٱ': return 'ا';   // آ أ إ ٱ -> ا
                case 'ى': case 'ی': return 'ي';                                  // ى ی -> ي
                case 'ة': return 'ه';                                                 // ة -> ه
                case 'ک': return 'ك';                                                 // ک -> ك
            }
            if (c >= '٠' && c <= '٩') return (char)('0' + (c - '٠'));
            if (c >= '۰' && c <= '۹') return (char)('0' + (c - '۰'));
            return char.ToLowerInvariant(c);
        }

        // n written in the digits `like` uses: Arabic-Indic, Persian or 0-9.
        internal static string Digits(long n, char like)
        {
            string s = n.ToString(CultureInfo.InvariantCulture);
            char zero = like >= '٠' && like <= '٩' ? '٠' : (like >= '۰' && like <= '۹' ? '۰' : '0');
            if (zero == '0') return s;
            var sb = new StringBuilder(s.Length);
            foreach (char d in s) sb.Append((char)(zero + (d - '0')));
            return sb.ToString();
        }

        // The value of a run of decimal digits in any script; -1 when it is not one.
        internal static long Number(string s)
        {
            long n = 0;
            foreach (char c in s)
            {
                int d = (int)char.GetNumericValue(c);
                if (d < 0 || d > 9 || !char.IsDigit(c)) return -1;
                n = n * 10 + d;
            }
            return n;
        }
    }
}
