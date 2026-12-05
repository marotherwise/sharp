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
        const string Model = "https://github.com/n0tmar/sharp/releases/download/model-v2/";
        const string ModelFile = "sharp-fixer-2b.gguf";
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
            new Part { File = ModelFile, Url = Model + ModelFile, Sha256 = "c8edb1a725da61f06523865e785bc6844f6a8ba8cf6afe49f5861935b680219e", Size = 1285207680 },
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
        // checked. Blocking: call it off the UI thread.
        internal static string Fix(string sentence)
        {
            if (!Worth(sentence)) return null;
            lock (gate)
            {
                if (broken || !Installed) return null;
                try
                {
                    if (engine == null) engine = new Llama(Dir, ModelFile);
                    lastUse = DateTime.UtcNow;
                    string fixedText = Correct(engine, sentence);
                    lastUse = DateTime.UtcNow;
                    return Accept(sentence, fixedText) ? fixedText : null;
                }
                catch { broken = true; Unload(); return null; }
            }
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

        // A fix is kept only if it looks like a correction, not a rewrite of the whole thing.
        static bool Accept(string before, string after)
        {
            if (string.IsNullOrEmpty(after)) return false;
            after = after.Trim();
            if (after == before.Trim()) return false;
            int d = Distance(before.Trim(), after);
            return d <= Math.Max(6, before.Length * 2 / 5);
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
        const string Prompt = "<|im_start|>system\nFix the English text. Reply with the corrected text only.<|im_end|>\n" +
                              "<|im_start|>user\n{0}<|im_end|>\n<|im_start|>assistant\n<think>\n\n</think>\n\n";

        static string Correct(Llama llm, string text)
        {
            string answer = llm.Complete(string.Format(Prompt, text), Math.Min(400, text.Length / 2 + 24));
            return answer == null ? null : answer.Trim();
        }

        // The model takes about 1.5 GB of memory while loaded, so let it go after a few idle minutes.
        static DateTime lastUse;
        static readonly Timer idle = new Timer(delegate
        {
            if (engine != null && DateTime.UtcNow - lastUse > TimeSpan.FromMinutes(5) && Monitor.TryEnter(gate))
                try { if (DateTime.UtcNow - lastUse > TimeSpan.FromMinutes(5)) Unload(); }
                finally { Monitor.Exit(gate); }
        }, null, 60000, 60000);
    }
}
