using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Sharp
{
    // Optional English text fixes. Sharp's own fine-tune of Qwen3.5-2B (Apache-2.0) runs on this
    // PC through llama.cpp; no text leaves it. Nothing here is loaded until the user downloads
    // the model in Settings.
    static class Grammar
    {
        internal class Part
        {
            internal string File, Url, Sha256, ZipEntry;
            internal long Size;
        }

        // Sharp's own model, trained with the scripts in model/llm. Every file is checked by SHA-256.
        const string Model = "https://github.com/marotherwise/sharp/releases/download/model-v3/";
        const string ModelFile = "sharp-fixer-2b-v3.gguf";
        // llama.cpp's own Windows build. Only the DLLs Sharp needs are read out of the zip,
        // with HTTP range requests. ggml picks the ggml-cpu build that suits the processor.
        const string Runtime = "https://github.com/ggml-org/llama.cpp/releases/download/b13002/llama-b13002-bin-win-cpu-x64.zip";

        static Part Dll(string name, string sha, long size)
        {
            return new Part { File = name, Url = Runtime, ZipEntry = name, Sha256 = sha, Size = size };
        }

        internal static readonly Part[] Parts =
        {
            Dll("libomp.dll", "1e4222f195d84e7355109d778e751dfe3c085e42c947f7fe3d7853181329dd40", 856064),
            Dll("ggml-base.dll", "55a3bdc7026782955925c1122b15944713fb1e7ad6ad49375a70e3b49a1aa994", 856064),
            Dll("ggml.dll", "8bbd9e1aace9fffe35138aa467825da955ca5575a7d36f5a0364beb8f5b6cbce", 78848),
            Dll("llama.dll", "19efcc134abc8f0736ae3675dc6fe5f9d4d2b6121616225ac01e903afb7229aa", 4300288),
            Dll("ggml-cpu-alderlake.dll", "85117bea09d94be81c501c118996be610402e79b580d909074f86fa7840294ce", 1510912),
            Dll("ggml-cpu-cannonlake.dll", "931152e64e50c88a9c00d8a6e8e1d28107adb61b976dc7bc75fc16030cf77a2a", 1746432),
            Dll("ggml-cpu-cascadelake.dll", "fdd58e8c984b7033ed48ddaeebc68d03841cc55b9d2392b9a0cbcc043992685d", 1715712),
            Dll("ggml-cpu-cooperlake.dll", "b3c7150313509de901b879a45ffff40b77595eda900ca485855b02b7f8f249e5", 1725440),
            Dll("ggml-cpu-haswell.dll", "a7b8de8bca0d5d3f0116e2ff9995b789edba3dd7899c686252888f536f25dd8a", 1517568),
            Dll("ggml-cpu-icelake.dll", "118cf25df7fe3ffbbbf8dcaf7f87fe8ad27e21d96d9034ebaab2d342f78ee31b", 1724416),
            Dll("ggml-cpu-ivybridge.dll", "5d6d84ce5bb8bfc1a01831d9ab05382e7b290f9ad31b7c1faf79d14dac84f910", 1383936),
            Dll("ggml-cpu-piledriver.dll", "4eb9ccae4d5942c1d7230c826e6016e4a814e4341e79ec7a852f48f5cdf9f15f", 1378816),
            Dll("ggml-cpu-sandybridge.dll", "d05ed79ddd1a2eda4b54f1f54ec09efec02034ee2dee8dd12b7cbd2b37506e15", 1355264),
            Dll("ggml-cpu-sapphirerapids.dll", "298d1c80e65a6eeff172b9007a6d278e31d1be357f86977879e0445ae140c2d2", 2003456),
            Dll("ggml-cpu-skylakex.dll", "e55e56fab25c84f49599955588b63ee5a709c663020ec831c9ce1c5803cc6728", 1738240),
            Dll("ggml-cpu-sse42.dll", "814740a0f8d032197ed4d25846fbc4172e7fe932f0de15594a179a13251313bf", 977408),
            Dll("ggml-cpu-x64.dll", "bd2c530012f87e5e8adffba0d877b2719d1a81ae214ac93a2481c34ff16e4d8e", 970240),
            Dll("ggml-cpu-zen4.dll", "e90068586d8e681d74eb5981677be3538368f37e04b792851898498e2f804d69", 1733632),
            new Part { File = ModelFile, Url = Model + ModelFile, Sha256 = "e34363fa6643ec5a2c497b70c3c08a16231acd74ed24ebbf8c6a768f848121d9", Size = 1285207680 },
            new Part { File = WordsFile, Url = Model + WordsFile, Sha256 = "f3bcf99e887b7c1bbdb3479f9a6ef38e80decae97525fe3929d5f37c163d793b", Size = 1859533 },
        };

        internal static string Dir { get { return Path.Combine(Program.DataDir, "grammar"); } }

        internal static bool Installed
        {
            get
            {
                // A size that doesn't match means an older model: download the new one.
                foreach (var p in Parts)
                {
                    var f = new FileInfo(Path.Combine(Dir, p.File));
                    if (!f.Exists || f.Length != p.Size) return false;
                }
                return true;
            }
        }

        internal static int DownloadMb
        {
            get { long n = 0; foreach (var p in Parts) n += p.Size; return (int)Math.Round(n / 1048576.0); }
        }

        /* ---------------- download ---------------- */

        // Downloads every part into the grammar folder. Each file is checked against its
        // SHA-256 before it is kept, so a broken or swapped file never gets loaded.
        // progress gets 0..100; returns null on success or a short error.
        internal static string Download(Action<int> progress, Func<bool> cancelled)
        {
            try
            {
                ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;   // TLS 1.2
                Directory.CreateDirectory(Dir);
                RemoveOthers();
                long total = 0, done = 0;
                foreach (var p in Parts) total += p.Size;
                foreach (var p in Parts)
                {
                    string dest = Path.Combine(Dir, p.File);
                    if (File.Exists(dest))
                    {
                        if (new FileInfo(dest).Length == p.Size) { done += p.Size; continue; }
                        File.Delete(dest);   // left over from an older model
                    }
                    string tmp = Path.Combine(Dir, p.File + ".part");
                    long baseDone = done;
                    string err = Fetch(p, tmp, delegate(long got)
                    {
                        if (progress != null && total > 0) progress((int)Math.Min(99, (baseDone + got) * 100 / total));
                    }, cancelled);
                    if (err != null) { TryDelete(tmp); return err; }
                    File.Move(tmp, dest);
                    done += p.Size;
                }
                if (progress != null) progress(100);
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        }

        static string Fetch(Part p, string tmp, Action<long> got, Func<bool> cancelled)
        {
            using (var src = p.ZipEntry == null ? Get(p.Url, -1, -1) : Entry(p.Url, p.ZipEntry))
            using (var dst = File.Create(tmp))
            using (var sha = SHA256.Create())
            {
                var buf = new byte[81920];
                long n = 0;
                int r;
                while ((r = src.Read(buf, 0, buf.Length)) > 0)
                {
                    if (cancelled != null && cancelled()) return "Cancelled";
                    dst.Write(buf, 0, r);
                    sha.TransformBlock(buf, 0, r, null, 0);
                    n += r;
                    got(n);
                }
                sha.TransformFinalBlock(buf, 0, 0);
                string hex = BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
                if (p.Sha256.Length > 0 && hex != p.Sha256)
                    return p.File + " did not match its checksum, so it was not kept.";
            }
            return null;
        }

        // The body of a GET, or of bytes [from, to] when from >= 0.
        static Stream Get(string url, long from, long to)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "Sharp";
            req.Timeout = 30000;
            req.ReadWriteTimeout = 30000;
            if (from >= 0) req.AddRange(from, to);
            var res = (HttpWebResponse)req.GetResponse();
            if (from >= 0 && res.StatusCode != HttpStatusCode.PartialContent)
            {
                res.Close();
                throw new IOException("The server does not allow partial downloads.");
            }
            return res.GetResponseStream();
        }

        static byte[] Bytes(string url, long from, long to)
        {
            using (var s = Get(url, from, to))
            using (var m = new MemoryStream())
            {
                s.CopyTo(m);
                return m.ToArray();
            }
        }

        // One file out of a remote zip: read the directory at its end (once per zip), then
        // fetch and inflate just that file's bytes.
        static Stream Entry(string url, string name)
        {
            byte[] dir;
            lock (dirs) dirs.TryGetValue(url, out dir);
            if (dir == null)
            {
                dir = ZipDirectory(url);
                lock (dirs) dirs[url] = dir;
            }

            for (int i = 0; i + 46 <= dir.Length && BitConverter.ToUInt32(dir, i) == 0x02014b50; )
            {
                int method = BitConverter.ToUInt16(dir, i + 10);
                long packed = BitConverter.ToUInt32(dir, i + 20);
                int nameLen = BitConverter.ToUInt16(dir, i + 28), extra = BitConverter.ToUInt16(dir, i + 30), note = BitConverter.ToUInt16(dir, i + 32);
                long local = BitConverter.ToUInt32(dir, i + 42);
                string entry = Encoding.UTF8.GetString(dir, i + 46, nameLen);
                if (entry == name)
                {
                    byte[] lh = Bytes(url, local, local + 29);
                    long data = local + 30 + BitConverter.ToUInt16(lh, 26) + BitConverter.ToUInt16(lh, 28);
                    var body = Get(url, data, data + packed - 1);
                    if (method == 0) return body;
                    if (method == 8) return new DeflateStream(body, CompressionMode.Decompress);
                    body.Close();
                    throw new IOException("The runtime package uses an unknown compression.");
                }
                i += 46 + nameLen + extra + note;
            }
            throw new IOException("The runtime package has no " + Path.GetFileName(name) + ".");
        }

        static readonly Dictionary<string, byte[]> dirs = new Dictionary<string, byte[]>();

        static byte[] ZipDirectory(string url)
        {
            long size;
            var head = (HttpWebRequest)WebRequest.Create(url);
            head.Method = "HEAD";
            head.UserAgent = "Sharp";
            using (var res = (HttpWebResponse)head.GetResponse()) size = res.ContentLength;
            if (size <= 22) throw new IOException("The runtime package is empty.");

            long tailAt = Math.Max(0, size - 65558);
            byte[] tail = Bytes(url, tailAt, size - 1);
            int e = -1;
            for (int i = tail.Length - 22; i >= 0; i--)
                if (tail[i] == 0x50 && tail[i + 1] == 0x4b && tail[i + 2] == 5 && tail[i + 3] == 6) { e = i; break; }
            if (e < 0) throw new IOException("The runtime package is not a zip.");
            long dirSize = BitConverter.ToUInt32(tail, e + 12), dirAt = BitConverter.ToUInt32(tail, e + 16);
            return dirAt >= tailAt ? Slice(tail, (int)(dirAt - tailAt), (int)dirSize) : Bytes(url, dirAt, dirAt + dirSize - 1);
        }

        static byte[] Slice(byte[] b, int at, int n)
        {
            var r = new byte[n];
            Buffer.BlockCopy(b, at, r, 0, n);
            return r;
        }

        internal static void Remove()
        {
            Unload();
            try { if (Directory.Exists(Dir)) Directory.Delete(Dir, true); } catch { }
        }

        static void TryDelete(string f) { try { File.Delete(f); } catch { } }

        // Files an older version of Sharp downloaded, such as the first ONNX model.
        static void RemoveOthers()
        {
            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in Parts) keep.Add(p.File);
            foreach (var f in Directory.GetFiles(Dir))
                if (!keep.Contains(Path.GetFileName(f))) TryDelete(f);
        }

        // Download state, shared so it keeps going when Settings is closed.
        internal static int Percent = -1;     // -1 when not downloading
        internal static string Error = "";
        internal static event Action Changed;
        static volatile bool stop;

        internal static void StartDownload()
        {
            if (Percent >= 0) return;
            Percent = 0; Error = ""; stop = false;
            Raise();
            System.Threading.Tasks.Task.Factory.StartNew(delegate
            {
                string err = Download(delegate(int p) { if (p != Percent) { Percent = p; Raise(); } }, delegate { return stop; });
                Percent = -1;
                Error = err ?? "";
                if (err == null) Program.GrammarOn = true;
                Raise();
            });
        }

        internal static void CancelDownload() { stop = true; }

        static void Raise() { var c = Changed; if (c != null) c(); }

        /* ---------------- correcting ---------------- */

        static readonly object gate = new object();
        static Llama engine;
        static bool broken;

        // The corrected sentence, or null when there is nothing to fix or it cannot be
        // checked. context is the text just before the sentence, so names and words the
        // writer already used are spelled the same way. Blocking: call it off the UI thread.
        internal static string Fix(string sentence, string context, Func<bool> still = null)
        {
            if (!Worth(sentence)) return null;
            context = context ?? "";
            lock (gate)
            {
                if (broken || !Installed || (still != null && !still())) return null;   // waited its turn: still wanted?
                try
                {
                    if (words == null) LoadWords();
                    if (engine == null) engine = new Llama(Dir, ModelFile);
                    lastUse = DateTime.UtcNow;
                    string fixedText = Correct(engine, sentence, context);
                    lastUse = DateTime.UtcNow;
                    return Accept(sentence, fixedText, context);
                }
                catch { broken = true; Unload(); return null; }
            }
        }

        // Loads the model in the background, so the first fix doesn't wait for it.
        static volatile bool warming;
        internal static void Warm()
        {
            if (engine != null || warming || broken) return;
            warming = true;
            System.Threading.Tasks.Task.Factory.StartNew(delegate
            {
                lock (gate)
                try
                {
                    if (broken || !Installed || engine != null) return;
                    try
                    {
                        if (words == null) LoadWords();
                        engine = new Llama(Dir, ModelFile);
                        Correct(engine, "Warm up.", "");   // reads the fixed part of the prompt once
                        lastUse = DateTime.UtcNow;
                    }
                    catch { broken = true; Unload(); }
                }
                finally { warming = false; }
            });
        }

        internal static void Unload()
        {
            lock (gate)
            {
                if (engine != null) { engine.Dispose(); engine = null; }
            }
        }

        static readonly Regex Skip = new Regex(@"[`*_~=|<>{}\[\]\\#@]|://|www\.|\d{3,}", RegexOptions.Compiled);

        // Plain English prose only: a few words, no markup, links, code or numbers.
        static bool Worth(string s)
        {
            if (s.Length < 8 || s.Length > 400) return false;
            if (Skip.IsMatch(s)) return false;
            int words = 0, letters = 0, ascii = 0;
            foreach (char c in s)
            {
                if (c == ' ') words++;
                if (char.IsLetter(c)) { letters++; if (c < 128) ascii++; }
            }
            return words >= 2 && letters > 0 && ascii * 10 >= letters * 9;
        }

        static readonly Regex WordRx = new Regex(@"[A-Za-z]+(?:['’][A-Za-z]+)*", RegexOptions.Compiled);

        // The fix as it will be offered, or null. A fix is kept only if it looks like a
        // correction, not a rewrite. It may not bring in a word that isn't English, unless the
        // writer used it nearby, nor change a name the writer uses. The writer's own spelling
        // is put back where the model swapped it for another country's (colour, color).
        static string Accept(string before, string after, string context)
        {
            if (string.IsNullOrEmpty(after)) return null;
            before = before.Trim();
            after = after.Trim();
            if (after == before || Distance(before, after) > Math.Max(6, before.Length * 2 / 5)) return null;

            var b = WordRx.Matches(before);
            var a = WordRx.Matches(after);
            var bw = Lower(b);
            var aw = Lower(a);
            var ctx = WordRx.Matches(context);
            var seen = new HashSet<string>(bw);
            var names = new HashSet<string>();
            foreach (Match m in ctx) { seen.Add(m.Value.ToLowerInvariant()); names.Add(m.Value); }

            int[] same = Align(bw, aw);   // the before word each after word kept, or -1
            var kept = new bool[b.Count];
            foreach (int i in same) if (i >= 0) kept[i] = true;
            // A name or term the writer uses in the text around it stays as they spell it.
            for (int i = 0; i < b.Count; i++)
                if (!kept[i] && Name(b[i], before, names)) return null;

            var put = new string[a.Count];
            int prev = -1;
            for (int j = 0; j < a.Count; j++)
            {
                string w = a[j].Value;
                if (same[j] >= 0)
                {
                    prev = same[j];
                    // Only the case changed: keep words like iPhone or NASA as the writer has them.
                    string was = b[same[j]].Value;
                    if (was != w && (InnerCaps(was) || Name(b[same[j]], before, names))) put[j] = was;
                    continue;
                }
                int next = b.Count;
                for (int k = j + 1; k < a.Count; k++) if (same[k] >= 0) { next = same[k]; break; }
                string own = null;
                for (int i = prev + 1; i < next && own == null; i++) if (Variants(bw[i], aw[j])) own = b[i].Value;
                if (own != null)
                {
                    put[j] = char.IsUpper(w[0]) ? char.ToUpperInvariant(own[0]) + own.Substring(1) : own;
                    continue;
                }
                if (seen.Contains(aw[j])) continue;   // the writer's own word, here or just before
                if (!Known(w)) return null;           // not English: better no fix than a wrong word
                if (char.IsUpper(w[0]) && !StartsSentence(after, a[j].Index) && w != "I" && !w.StartsWith("I'") && !w.StartsWith("I’"))
                    return null;                      // a name or acronym the writer never wrote
            }

            var sb = new StringBuilder(after);
            for (int j = a.Count - 1; j >= 0; j--)
                if (put[j] != null) { sb.Remove(a[j].Index, a[j].Length); sb.Insert(a[j].Index, put[j]); }
            string result = sb.ToString();
            return result == before ? null : result;
        }

        static string[] Lower(MatchCollection ms)
        {
            var r = new string[ms.Count];
            for (int i = 0; i < r.Length; i++) r[i] = ms[i].Value.Replace('’', '\'').ToLowerInvariant();
            return r;
        }

        // Longest common subsequence of two word lists: for each word of b, the word of a it
        // matches, or -1 for a word the fix put in.
        static int[] Align(string[] a, string[] b)
        {
            var n = new int[a.Length + 1, b.Length + 1];
            for (int i = a.Length - 1; i >= 0; i--)
                for (int j = b.Length - 1; j >= 0; j--)
                    n[i, j] = a[i] == b[j] ? n[i + 1, j + 1] + 1 : Math.Max(n[i + 1, j], n[i, j + 1]);
            var r = new int[b.Length];
            for (int j = 0; j < r.Length; j++) r[j] = -1;
            for (int i = 0, j = 0; i < a.Length && j < b.Length; )
            {
                if (a[i] == b[j]) { r[j] = i; i++; j++; }
                else if (n[i + 1, j] >= n[i, j + 1]) i++;
                else j++;
            }
            return r;
        }

        // A capitalized word in the middle of a sentence that the writer also uses nearby.
        static bool Name(Match m, string s, HashSet<string> nearby)
        {
            return char.IsUpper(m.Value[0]) && nearby.Contains(m.Value) && !StartsSentence(s, m.Index) && m.Value != "I";
        }

        static bool InnerCaps(string w)
        {
            for (int i = 1; i < w.Length; i++) if (char.IsUpper(w[i])) return true;
            return false;
        }

        static bool StartsSentence(string s, int at)
        {
            int i = at - 1;
            while (i >= 0 && (s[i] == ' ' || s[i] == '"' || s[i] == '\'' || s[i] == '(' || s[i] == '“')) i--;
            return i < 0 || s[i] == '.' || s[i] == '!' || s[i] == '?' || s[i] == ':';
        }

        /* ---------------- the word list ---------------- */

        // English words and their country spellings (model/llm/make_words.py), from the
        // English Speller Database by Kevin Atkinson.
        const string WordsFile = "sharp-words.txt";
        static HashSet<string> words;
        static Dictionary<string, List<int>> spellings;   // word -> group * 8 + its part

        static void LoadWords()
        {
            var known = new HashSet<string>(StringComparer.Ordinal);
            var groups = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            int g = 0;
            foreach (string line in File.ReadLines(Path.Combine(Dir, WordsFile)))
            {
                if (line.Length == 0 || line[0] == '#') continue;
                if (line.IndexOf('|') < 0) { known.Add(line.ToLowerInvariant()); continue; }
                string[] parts = line.Split('|');
                for (int p = 0; p < parts.Length && p < 8; p++)
                    foreach (string w in parts[p].Split(' '))
                    {
                        if (w.Length == 0) continue;
                        known.Add(w);
                        List<int> l;
                        if (!groups.TryGetValue(w, out l)) groups[w] = l = new List<int>();
                        l.Add(g * 8 + p);
                    }
                g++;
            }
            spellings = groups;
            words = known;
        }

        static bool Known(string w)
        {
            w = w.Replace('’', '\'').ToLowerInvariant();
            if (words.Contains(w)) return true;
            return w.EndsWith("'s") && words.Contains(w.Substring(0, w.Length - 2));
        }

        // The same word spelled for another country: colour and color, realise and realize.
        static bool Variants(string x, string y)
        {
            List<int> gx, gy;
            if (x == y || !spellings.TryGetValue(x, out gx) || !spellings.TryGetValue(y, out gy)) return false;
            foreach (int i in gx)
                foreach (int j in gy)
                    if (i / 8 == j / 8 && i != j) return true;
            return false;
        }

        static int Distance(string a, string b)
        {
            var prev = new int[b.Length + 1];
            var cur = new int[b.Length + 1];
            for (int j = 0; j <= b.Length; j++) prev[j] = j;
            for (int i = 1; i <= a.Length; i++)
            {
                cur[0] = i;
                for (int j = 1; j <= b.Length; j++)
                    cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                var t = prev; prev = cur; cur = t;
            }
            return prev[b.Length];
        }


        /* ---------------- the model ---------------- */

        // The prompt Sharp's model was trained with (model/llm/train_llm.py): keep them in step.
        // Head never changes, so the model reads it once (see Llama.Complete).
        const string Head = "<|im_start|>system\n" + Instruction + "<|im_end|>\n<|im_start|>user\n";
        const string Tail = "{0}<|im_end|>\n<|im_start|>assistant\n<think>\n\n</think>\n\n";
        const string Instruction = "Fix the English text. Keep the writer's spelling (British, American or any other English), " +
                              "names and words. Reply with the corrected text only.";

        static string Correct(Llama llm, string text, string context)
        {
            string user = context.Length == 0 ? text : "Earlier text: " + context + "\n\nText to fix: " + text;
            string answer = llm.Complete(Head, string.Format(Tail, user), Math.Min(400, text.Length / 2 + 24));
            return answer == null ? null : answer.Trim();
        }

        // The text before a sentence, as the model sees it: a couple of sentences (every word costs time),
        // starting at a word, on one line.
        internal static string Context(string before)
        {
            string s = Regex.Replace(before, @"\s+", " ").Trim();
            if (s.Length <= 250) return s;
            s = s.Substring(s.Length - 250);
            int sp = s.IndexOf(' ');
            return sp < 0 ? s : s.Substring(sp + 1);
        }

        // The model takes about 1.5 GB of memory while loaded, so let it go after a quarter hour unused.
        static DateTime lastUse;
        static readonly Timer idle = new Timer(delegate
        {
            if (engine != null && DateTime.UtcNow - lastUse > TimeSpan.FromMinutes(15) && Monitor.TryEnter(gate))
                try { if (DateTime.UtcNow - lastUse > TimeSpan.FromMinutes(15)) Unload(); }
                finally { Monitor.Exit(gate); }
        }, null, 60000, 60000);
    }
}
