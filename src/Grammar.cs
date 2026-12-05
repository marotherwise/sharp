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
    // Optional English grammar fixes. A small T5 model (Sharp's own fine-tune of Unbabel
    // gec-t5_small, 60M parameters, INT8) runs on this PC through ONNX Runtime; no text leaves it.
    // Nothing here is loaded until the user downloads the model in Settings.
    static class Grammar
    {
        internal class Part
        {
            internal string File, Url, Sha256, ZipEntry;
            internal long Size;
        }

        // Sharp's own model, trained with the scripts in model/. Every file is checked by SHA-256.
        const string Model = "https://github.com/n0tmar/sharp/releases/download/model-v1/";
        // onnxruntime.dll comes out of Microsoft's own NuGet package. Only that one file
        // is read from it, with HTTP range requests, instead of the whole 108 MB package.
        const string Runtime = "https://api.nuget.org/v3-flatcontainer/microsoft.ml.onnxruntime/1.20.1/microsoft.ml.onnxruntime.1.20.1.nupkg";

        internal static readonly Part[] Parts =
        {
            new Part { File = "onnxruntime.dll", Url = Runtime, ZipEntry = "runtimes/win-x64/native/onnxruntime.dll", Sha256 = "4cb41e89b8bf30578e1dd95e9c40292d61974a4bfcd666409302c4f0c5aa8ce0", Size = 11569696 },
            new Part { File = "encoder_model.onnx", Url = Model + "encoder_model.onnx", Sha256 = "87fd0bdf9507c4b73b5a40b94a66df492d562509457d2a5022750ecc91fecdee", Size = 35582624 },
            new Part { File = "decoder_model.onnx", Url = Model + "decoder_model.onnx", Sha256 = "37b6153d89c896df73a580a2e90bee9ff208bcb5f0d1574859a82745bedf77dc", Size = 58584329 },
            new Part { File = "tokenizer.json", Url = Model + "tokenizer.json", Sha256 = "b43475fe53cdb92de6fe7f9572cbb642abbbe4fb7fd1dac0f007200bfbc33b04", Size = 2422267 },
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

        // One file out of a remote zip: read the directory at its end, then fetch and
        // inflate just that file's bytes.
        static Stream Entry(string url, string name)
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
            byte[] dir = dirAt >= tailAt ? Slice(tail, (int)(dirAt - tailAt), (int)dirSize) : Bytes(url, dirAt, dirAt + dirSize - 1);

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
        static Engine engine;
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
                    if (engine == null) engine = new Engine(Dir);
                    string fixedText = engine.Correct(sentence);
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
            if (s.Length < 8 || s.Length > 300) return false;
            if (Skip.IsMatch(s)) return false;
            int words = 0, letters = 0, ascii = 0;
            foreach (char c in s)
            {
                if (c == ' ') words++;
                if (char.IsLetter(c)) { letters++; if (c < 128) ascii++; }
            }
            return words >= 2 && letters > 0 && ascii * 10 >= letters * 9;
        }

        // A fix is kept only if it looks like a correction, not a rewrite.
        static bool Accept(string before, string after)
        {
            if (string.IsNullOrEmpty(after)) return false;
            after = after.Trim();
            if (after == before.Trim()) return false;
            int d = Distance(before.Trim(), after);
            return d <= Math.Max(4, before.Length / 4);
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

        // Encoder once, then the decoder greedily one token at a time. Sentences are
        // short, so re-running the decoder without a cache is fast enough.
        class Engine : IDisposable
        {
            const long Pad = 0, Eos = 1;
            readonly Ort ort;
            readonly IntPtr encoder, decoder;
            readonly Tokenizer tok;

            internal Engine(string dir)
            {
                ort = new Ort(Path.Combine(dir, "onnxruntime.dll"));
                encoder = ort.Session(Path.Combine(dir, "encoder_model.onnx"));
                decoder = ort.Session(Path.Combine(dir, "decoder_model.onnx"));
                tok = new Tokenizer(File.ReadAllText(Path.Combine(dir, "tokenizer.json"), Encoding.UTF8));
            }

            internal string Correct(string sentence)
            {
                var ids = tok.Encode("gec: " + sentence);
                if (ids == null) return null;
                int n = ids.Length;
                var mask = new long[n];
                for (int i = 0; i < n; i++) mask[i] = 1;

                using (var inIds = ort.Tensor(ids, 1, n))
                using (var inMask = ort.Tensor(mask, 1, n))
                using (var hidden = ort.Run(encoder, new[] { "input_ids", "attention_mask" }, new[] { inIds, inMask }, "last_hidden_state"))
                {
                    var outIds = new List<long> { Pad };
                    int max = Math.Min(160, n * 3 / 2 + 8);
                    while (outIds.Count < max)
                    {
                        var dec = outIds.ToArray();
                        long next;
                        using (var decIds = ort.Tensor(dec, 1, dec.Length))
                        using (var logits = ort.Run(decoder, new[] { "encoder_attention_mask", "input_ids", "encoder_hidden_states" },
                                                    new[] { inMask, decIds, hidden }, "logits"))
                            next = logits.ArgMaxLast();
                        if (next == Eos) break;
                        outIds.Add(next);
                    }
                    if (outIds.Count >= max) return null;
                    outIds.RemoveAt(0);
                    return tok.Decode(outIds);
                }
            }

            public void Dispose()
            {
                ort.ReleaseSession(decoder);
                ort.ReleaseSession(encoder);
                ort.Dispose();
            }
        }

        /* ---------------- tokenizer ---------------- */

        // SentencePiece unigram, read from the model's tokenizer.json: words get a "▁"
        // prefix and each is split into the pieces with the best total score.
        class Tokenizer
        {
            const char Space = '\u2581';
            readonly Dictionary<string, int> ids = new Dictionary<string, int>();
            readonly List<string> pieces = new List<string>();
            readonly List<double> scores = new List<double>();
            readonly int maxLen;

            static readonly Regex Entry = new Regex(@"\[\s*""((?:\\.|[^""\\])*)""\s*,\s*(-?[0-9.eE+-]+)\s*\]", RegexOptions.Compiled);

            internal Tokenizer(string json)
            {
                int v = json.IndexOf("\"vocab\"", json.IndexOf("\"model\"", StringComparison.Ordinal), StringComparison.Ordinal);
                if (v < 0) throw new InvalidDataException("tokenizer.json has no vocab");
                for (var m = Entry.Match(json, v); m.Success; m = m.NextMatch())
                {
                    string piece = Regex.Unescape(m.Groups[1].Value);
                    if (!ids.ContainsKey(piece)) ids[piece] = pieces.Count;
                    pieces.Add(piece);
                    scores.Add(double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
                    maxLen = Math.Max(maxLen, piece.Length);
                }
                if (pieces.Count < 1000) throw new InvalidDataException("tokenizer.json vocab is too small");
            }

            // Token ids ending in </s>, or null when a character is unknown to the model.
            internal long[] Encode(string text)
            {
                text = Regex.Replace(text.Normalize(NormalizationForm.FormKC), @"\s+", " ").Trim();
                var res = new List<long>();
                foreach (string w in text.Split(' '))
                {
                    if (!Piece(Space + w, res)) return null;
                }
                res.Add(1);
                return res.ToArray();
            }

            bool Piece(string w, List<long> res)
            {
                int n = w.Length;
                var best = new double[n + 1];
                var from = new int[n + 1];
                var id = new int[n + 1];
                for (int i = 1; i <= n; i++) best[i] = double.NegativeInfinity;
                for (int end = 1; end <= n; end++)
                    for (int len = 1; len <= Math.Min(maxLen, end); len++)
                    {
                        if (double.IsNegativeInfinity(best[end - len])) continue;
                        int k;
                        if (!ids.TryGetValue(w.Substring(end - len, len), out k)) continue;
                        double s = best[end - len] + scores[k];
                        if (s > best[end]) { best[end] = s; from[end] = end - len; id[end] = k; }
                    }
                if (double.IsNegativeInfinity(best[n])) return false;
                var stack = new List<long>();
                for (int i = n; i > 0; i = from[i]) stack.Add(id[i]);
                stack.Reverse();
                res.AddRange(stack);
                return true;
            }

            internal string Decode(List<long> outIds)
            {
                var sb = new StringBuilder();
                foreach (long i in outIds)
                {
                    if (i < 3 || i >= pieces.Count) continue;
                    string p = pieces[(int)i];
                    if (p.StartsWith("<extra_id_")) continue;
                    sb.Append(p);
                }
                return sb.ToString().Replace(Space, ' ').Trim();
            }
        }

        /* ---------------- ONNX Runtime, through its C API ---------------- */

        // Just the handful of C API calls the model needs, read from the OrtApi
        // function table. Slot numbers come from onnxruntime_c_api.h and never change
        // between releases (new calls are only ever appended).
        class Ort : IDisposable
        {
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            static extern IntPtr LoadLibrary(string path);
            [DllImport("kernel32.dll")]
            static extern IntPtr GetProcAddress(IntPtr module, string name);

            const int ApiVersion = 20;
            const int SlotGetErrorMessage = 2, SlotCreateEnv = 3, SlotCreateSession = 7, SlotRun = 9,
                      SlotCreateSessionOptions = 10, SlotSetGraphOptimization = 23, SlotSetIntraOpThreads = 24,
                      SlotCreateTensorWithData = 49, SlotGetTensorMutableData = 51, SlotGetDimensionsCount = 61,
                      SlotGetDimensions = 62, SlotGetTensorTypeAndShape = 65, SlotCreateCpuMemoryInfo = 69,
                      SlotReleaseEnv = 92, SlotReleaseStatus = 93, SlotReleaseMemoryInfo = 94, SlotReleaseSession = 95,
                      SlotReleaseValue = 96, SlotReleaseTensorTypeAndShapeInfo = 99, SlotReleaseSessionOptions = 100;

            [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr GetApiBaseFn();
            [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr GetApiFn(uint version);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr ErrorMessageFn(IntPtr status);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr CreateEnvFn(int level, [MarshalAs(UnmanagedType.LPStr)] string id, out IntPtr env);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr CreateSessionFn(IntPtr env, [MarshalAs(UnmanagedType.LPWStr)] string path, IntPtr options, out IntPtr session);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr RunFn(IntPtr session, IntPtr runOptions, IntPtr[] inNames, IntPtr[] inputs, UIntPtr inCount, IntPtr[] outNames, UIntPtr outCount, IntPtr[] outputs);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr OutPtrFn(out IntPtr result);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr SetIntFn(IntPtr options, int value);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr CreateTensorFn(IntPtr info, IntPtr data, UIntPtr bytes, long[] shape, UIntPtr dims, int type, out IntPtr value);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr GetPtrFn(IntPtr value, out IntPtr result);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr GetCountFn(IntPtr info, out UIntPtr count);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr GetDimsFn(IntPtr info, long[] dims, UIntPtr count);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr CpuInfoFn(int allocator, int memType, out IntPtr info);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void ReleaseFn(IntPtr handle);

            readonly IntPtr api, env, options, cpu;

            internal Ort(string dll)
            {
                IntPtr lib = LoadLibrary(dll);
                if (lib == IntPtr.Zero) throw new DllNotFoundException(dll);
                var getBase = Fn<GetApiBaseFn>(GetProcAddress(lib, "OrtGetApiBase"));
                var getApi = Fn<GetApiFn>(Marshal.ReadIntPtr(getBase()));
                api = getApi(ApiVersion);
                if (api == IntPtr.Zero) throw new NotSupportedException("ONNX Runtime is too old");
                Check(Slot<CreateEnvFn>(SlotCreateEnv)(3, "sharp", out env));
                Check(Slot<OutPtrFn>(SlotCreateSessionOptions)(out options));
                Check(Slot<SetIntFn>(SlotSetIntraOpThreads)(options, Math.Max(1, Math.Min(4, Environment.ProcessorCount / 2))));
                Check(Slot<SetIntFn>(SlotSetGraphOptimization)(options, 99));
                Check(Slot<CpuInfoFn>(SlotCreateCpuMemoryInfo)(1, 0, out cpu));
            }

            static T Fn<T>(IntPtr p) where T : class { return (T)(object)Marshal.GetDelegateForFunctionPointer(p, typeof(T)); }
            T Slot<T>(int slot) where T : class { return Fn<T>(Marshal.ReadIntPtr(api, slot * IntPtr.Size)); }

            void Check(IntPtr status)
            {
                if (status == IntPtr.Zero) return;
                string msg = Marshal.PtrToStringAnsi(Slot<ErrorMessageFn>(SlotGetErrorMessage)(status));
                Slot<ReleaseFn>(SlotReleaseStatus)(status);
                throw new InvalidOperationException("ONNX Runtime: " + msg);
            }

            internal IntPtr Session(string path)
            {
                IntPtr s;
                Check(Slot<CreateSessionFn>(SlotCreateSession)(env, path, options, out s));
                return s;
            }

            internal void ReleaseSession(IntPtr s) { if (s != IntPtr.Zero) Slot<ReleaseFn>(SlotReleaseSession)(s); }

            internal Value Tensor(long[] data, params long[] shape)
            {
                var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
                IntPtr v;
                try
                {
                    Check(Slot<CreateTensorFn>(SlotCreateTensorWithData)(cpu, pin.AddrOfPinnedObject(), (UIntPtr)(ulong)(data.Length * 8),
                        shape, (UIntPtr)(ulong)shape.Length, 7, out v));
                }
                catch { pin.Free(); throw; }
                return new Value(this, v, pin);
            }

            internal Value Run(IntPtr session, string[] inNames, Value[] inputs, string outName)
            {
                var names = new IntPtr[inNames.Length];
                var outName8 = Utf8(outName);
                try
                {
                    for (int i = 0; i < names.Length; i++) names[i] = Utf8(inNames[i]);
                    var vals = new IntPtr[inputs.Length];
                    for (int i = 0; i < vals.Length; i++) vals[i] = inputs[i].Handle;
                    var outs = new IntPtr[1];
                    Check(Slot<RunFn>(SlotRun)(session, IntPtr.Zero, names, vals, (UIntPtr)(ulong)vals.Length,
                        new[] { outName8 }, (UIntPtr)1u, outs));
                    return new Value(this, outs[0], default(GCHandle));
                }
                finally
                {
                    foreach (var p in names) if (p != IntPtr.Zero) Marshal.FreeHGlobal(p);
                    Marshal.FreeHGlobal(outName8);
                }
            }

            static IntPtr Utf8(string s)
            {
                var b = Encoding.UTF8.GetBytes(s + "\0");
                var p = Marshal.AllocHGlobal(b.Length);
                Marshal.Copy(b, 0, p, b.Length);
                return p;
            }

            // Index of the largest value in the last row of a [1, t, vocab] float tensor.
            internal long ArgMaxLast(IntPtr value)
            {
                IntPtr info, data;
                Check(Slot<GetPtrFn>(SlotGetTensorTypeAndShape)(value, out info));
                long[] dims;
                try
                {
                    UIntPtr count;
                    Check(Slot<GetCountFn>(SlotGetDimensionsCount)(info, out count));
                    dims = new long[(int)count];
                    Check(Slot<GetDimsFn>(SlotGetDimensions)(info, dims, count));
                }
                finally { Slot<ReleaseFn>(SlotReleaseTensorTypeAndShapeInfo)(info); }
                if (dims.Length != 3) throw new InvalidDataException("unexpected logits shape");
                Check(Slot<GetPtrFn>(SlotGetTensorMutableData)(value, out data));
                int vocab = (int)dims[2];
                var row = new float[vocab];
                Marshal.Copy(IntPtr.Add(data, (int)((dims[1] - 1) * vocab * 4)), row, 0, vocab);
                int best = 0;
                for (int i = 1; i < vocab; i++) if (row[i] > row[best]) best = i;
                return best;
            }

            internal void ReleaseValue(IntPtr v) { if (v != IntPtr.Zero) Slot<ReleaseFn>(SlotReleaseValue)(v); }

            public void Dispose()
            {
                Slot<ReleaseFn>(SlotReleaseMemoryInfo)(cpu);
                Slot<ReleaseFn>(SlotReleaseSessionOptions)(options);
                Slot<ReleaseFn>(SlotReleaseEnv)(env);
            }
        }

        // An OrtValue, plus the pinned array behind it when it wraps managed memory.
        class Value : IDisposable
        {
            readonly Ort ort;
            internal readonly IntPtr Handle;
            GCHandle pin;

            internal Value(Ort ort, IntPtr handle, GCHandle pin) { this.ort = ort; Handle = handle; this.pin = pin; }

            internal long ArgMaxLast() { return ort.ArgMaxLast(Handle); }

            public void Dispose()
            {
                ort.ReleaseValue(Handle);
                if (pin.IsAllocated) pin.Free();
            }
        }
    }
}
