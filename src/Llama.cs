using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Sharp
{
    // A language model run through llama.cpp's C API (llama.dll and the ggml DLLs next to it).
    // The DLLs and the structs below match one pinned llama.cpp release (see Grammar.Parts);
    // a check of known default values at load time catches a mismatch before anything runs.
    sealed class Llama : IDisposable
    {
        IntPtr model, ctx, vocab;
        readonly int nVocab;
        static readonly LogFn Quiet = delegate { };   // kept alive: llama.dll holds on to it

        internal Llama(string dir, string modelFile)
        {
            Native.Load(dir);

            var mp = Native.model_default_params();
            var cp = Native.context_default_params();
            if (mp.n_gpu_layers != -1 || mp.load_mode != -1 || mp.use_extra_bufts != 1 ||
                cp.n_batch != 2048 || cp.n_ubatch != 512 || cp.type_k != 1 || cp.no_perf != 1 || cp.kv_unified != 0)
                throw new InvalidDataException("llama.dll is not the version Sharp was built for.");

            mp.n_gpu_layers = 0;   // the CPU build: everything runs on the processor
            model = Native.model_load_from_file(Path.Combine(dir, modelFile), mp);
            if (model == IntPtr.Zero) throw new InvalidDataException("The grammar model could not be loaded.");

            int threads = Math.Max(1, Math.Min(8, Environment.ProcessorCount / 2));
            cp.n_ctx = 1024;
            cp.n_batch = 1024;
            cp.n_threads = threads;
            cp.n_threads_batch = Math.Max(1, Math.Min(16, Environment.ProcessorCount));   // reading the prompt gains from every core
            ctx = Native.init_from_model(model, cp);
            if (ctx == IntPtr.Zero) throw new InvalidDataException("The grammar model could not start.");
            vocab = Native.model_get_vocab(model);
            nVocab = Native.vocab_n_tokens(vocab);
        }

        // The model's memory right after the part of the prompt that never changes, so each
        // call reads only its own text. A copy of the state, not a cut of the memory: the
        // model has recurrent layers, which cannot be rolled back to a position.
        string fixedPart;
        byte[] fixedState;
        int fixedTokens;

        // Greedy decoding of the model's answer to fixedPrefix + prompt, at most maxTokens long.
        // Null when the answer doesn't fit: better no fix than half of one.
        internal string Complete(string fixedPrefix, string prompt, int maxTokens)
        {
            IntPtr mem = Native.get_memory(ctx);
            if (fixedPart != fixedPrefix)
            {
                fixedState = null;
                Native.memory_clear(mem, 1);
                int[] head = Tokenize(fixedPrefix);
                Decode(head, head.Length);
                var size = Native.state_seq_get_size(ctx, 0);
                var buf = new byte[(long)size];
                if ((ulong)Native.state_seq_get_data(ctx, buf, size, 0) == (ulong)size) fixedState = buf;
                fixedPart = fixedState != null ? fixedPrefix : null;   // not saved: read it again next time
                fixedTokens = head.Length;
            }
            else
            {
                Native.memory_clear(mem, 1);
                if (Native.state_seq_set_data(ctx, fixedState, (UIntPtr)fixedState.Length, 0) == UIntPtr.Zero)
                    throw new InvalidDataException("The model state could not be restored.");
            }
            int[] input = Tokenize(prompt);
            if (fixedTokens + input.Length + maxTokens > 1000) return null;
            Decode(input, input.Length);
            var bytes = new List<byte>();
            var piece = new byte[64];
            var one = new int[1];
            for (int n = 0; n < maxTokens; n++)
            {
                int tok = Best(Native.get_logits_ith(ctx, -1));
                if (Native.vocab_is_eog(vocab, tok) != 0) return Encoding.UTF8.GetString(bytes.ToArray());
                int len = Native.token_to_piece(vocab, tok, piece, piece.Length, 0, 0);
                for (int i = 0; i < len; i++) bytes.Add(piece[i]);
                one[0] = tok;
                Decode(one, 1);
            }
            return null;
        }

        int[] Tokenize(string text)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(text);
            var tokens = new int[utf8.Length + 8];
            int n = Native.tokenize(vocab, utf8, utf8.Length, tokens, tokens.Length, 0, 1);
            if (n < 0) throw new InvalidDataException("The text could not be tokenized.");
            Array.Resize(ref tokens, n);
            return tokens;
        }

        void Decode(int[] tokens, int n)
        {
            var pin = GCHandle.Alloc(tokens, GCHandleType.Pinned);
            try
            {
                int r = Native.decode(ctx, Native.batch_get_one(pin.AddrOfPinnedObject(), n));
                if (r != 0) throw new InvalidDataException("llama_decode failed (" + r + ").");
            }
            finally { pin.Free(); }
        }

        float[] row;

        int Best(IntPtr logits)
        {
            if (row == null) row = new float[nVocab];
            Marshal.Copy(logits, row, 0, nVocab);
            int best = 0;
            for (int i = 1; i < row.Length; i++) if (row[i] > row[best]) best = i;
            return best;
        }

        public void Dispose()
        {
            if (ctx != IntPtr.Zero) { Native.free(ctx); ctx = IntPtr.Zero; }
            if (model != IntPtr.Zero) { Native.model_free(model); model = IntPtr.Zero; }
        }

        /* ---------------- the C API ---------------- */

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate void LogFn(int level, IntPtr text, IntPtr user);

        [StructLayout(LayoutKind.Sequential)]
        struct ModelParams
        {
            public IntPtr devices, tensor_buft_overrides;
            public int n_gpu_layers, split_mode, load_mode, lazy_mode, main_gpu;
            public IntPtr tensor_split, progress_callback, progress_callback_user_data, kv_overrides;
            public byte vocab_only, check_tensors, use_extra_bufts, no_host, no_alloc, load_mtp;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct ContextParams
        {
            public uint n_ctx, n_batch, n_ubatch, n_seq_max, n_rs_seq, n_outputs_max, n_outputs_max_per_seq;
            public int n_threads, n_threads_batch;
            public int ctx_type, rope_scaling_type, pooling_type, attention_type, flash_attn_type;
            public float rope_freq_base, rope_freq_scale, yarn_ext_factor, yarn_attn_factor, yarn_beta_fast, yarn_beta_slow;
            public uint yarn_orig_ctx;
            public IntPtr cb_eval, cb_eval_user_data;
            public int type_k, type_v;
            public UIntPtr moe_cache_size;
            public float moe_cache_cpu_share;
            public IntPtr abort_callback, abort_callback_data;
            public byte embeddings, offload_kqv, no_perf, op_offload, swa_full, kv_unified;
            public IntPtr samplers;
            public UIntPtr n_samplers;
            public IntPtr ctx_other;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Batch
        {
            public int n_tokens;
            public IntPtr token, embd, pos, n_seq_id, seq_id, logits;
        }

        static class Native
        {
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void VoidFn();
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void PathFn(byte[] dirUtf8);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void LogSetFn(LogFn fn, IntPtr user);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate ModelParams ModelDefaultsFn();
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate ContextParams ContextDefaultsFn();
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate IntPtr LoadFn(byte[] pathUtf8, ModelParams p);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate IntPtr InitFn(IntPtr model, ContextParams p);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void FreeFn(IntPtr p);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate IntPtr GetFn(IntPtr p);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int CountFn(IntPtr p);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void ClearFn(IntPtr mem, byte data);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int TokenizeFn(IntPtr vocab, byte[] text, int len, int[] tokens, int max, byte addSpecial, byte parseSpecial);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int PieceFn(IntPtr vocab, int token, byte[] buf, int len, int lstrip, byte special);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate Batch BatchFn(IntPtr tokens, int n);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int DecodeFn(IntPtr ctx, Batch b);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate IntPtr LogitsFn(IntPtr ctx, int i);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate byte IsEogFn(IntPtr vocab, int token);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate UIntPtr StateSizeFn(IntPtr ctx, int seq);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate UIntPtr StateCopyFn(IntPtr ctx, byte[] buf, UIntPtr size, int seq);

            internal static ModelDefaultsFn model_default_params;
            internal static ContextDefaultsFn context_default_params;
            static LoadFn load;
            internal static InitFn init_from_model;
            internal static FreeFn free, model_free;
            internal static GetFn model_get_vocab, get_memory;
            internal static CountFn vocab_n_tokens;
            internal static ClearFn memory_clear;
            internal static TokenizeFn tokenize;
            internal static PieceFn token_to_piece;
            internal static BatchFn batch_get_one;
            internal static DecodeFn decode;
            internal static LogitsFn get_logits_ith;
            internal static IsEogFn vocab_is_eog;
            internal static StateSizeFn state_seq_get_size;
            internal static StateCopyFn state_seq_get_data, state_seq_set_data;

            internal static IntPtr model_load_from_file(string path, ModelParams p)
            {
                return load(Encoding.UTF8.GetBytes(path + "\0"), p);
            }

            static bool loaded;

            // The DLLs are loaded by full path, dependencies first, so nothing else on the
            // PATH can stand in for them. Then ggml picks the CPU build that suits this processor.
            internal static void Load(string dir)
            {
                if (loaded) return;
                if (LoadLibraryEx("msvcp140.dll", IntPtr.Zero, 0) == IntPtr.Zero)
                    throw new DllNotFoundException("Grammar fix needs the Microsoft Visual C++ Redistributable (x64).");
                IntPtr ggml = IntPtr.Zero, llama = IntPtr.Zero;
                foreach (var name in new[] { "libomp.dll", "ggml-base.dll", "ggml.dll", "llama.dll" })
                {
                    IntPtr h = LoadLibraryEx(Path.Combine(dir, name), IntPtr.Zero, LoadWithAlteredSearchPath);
                    if (h == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not load " + name);
                    if (name == "ggml.dll") ggml = h;
                    if (name == "llama.dll") llama = h;
                }
                Fn<LogSetFn>(llama, "llama_log_set")(Quiet, IntPtr.Zero);
                Fn<PathFn>(ggml, "ggml_backend_load_all_from_path")(Encoding.UTF8.GetBytes(dir + "\0"));
                Fn<VoidFn>(llama, "llama_backend_init")();

                model_default_params = Fn<ModelDefaultsFn>(llama, "llama_model_default_params");
                context_default_params = Fn<ContextDefaultsFn>(llama, "llama_context_default_params");
                load = Fn<LoadFn>(llama, "llama_model_load_from_file");
                init_from_model = Fn<InitFn>(llama, "llama_init_from_model");
                free = Fn<FreeFn>(llama, "llama_free");
                model_free = Fn<FreeFn>(llama, "llama_model_free");
                model_get_vocab = Fn<GetFn>(llama, "llama_model_get_vocab");
                get_memory = Fn<GetFn>(llama, "llama_get_memory");
                vocab_n_tokens = Fn<CountFn>(llama, "llama_vocab_n_tokens");
                memory_clear = Fn<ClearFn>(llama, "llama_memory_clear");
                tokenize = Fn<TokenizeFn>(llama, "llama_tokenize");
                token_to_piece = Fn<PieceFn>(llama, "llama_token_to_piece");
                batch_get_one = Fn<BatchFn>(llama, "llama_batch_get_one");
                decode = Fn<DecodeFn>(llama, "llama_decode");
                get_logits_ith = Fn<LogitsFn>(llama, "llama_get_logits_ith");
                vocab_is_eog = Fn<IsEogFn>(llama, "llama_vocab_is_eog");
                state_seq_get_size = Fn<StateSizeFn>(llama, "llama_state_seq_get_size");
                state_seq_get_data = Fn<StateCopyFn>(llama, "llama_state_seq_get_data");
                state_seq_set_data = Fn<StateCopyFn>(llama, "llama_state_seq_set_data");
                loaded = true;
            }

            static T Fn<T>(IntPtr module, string name) where T : class
            {
                IntPtr p = GetProcAddress(module, name);
                if (p == IntPtr.Zero) throw new EntryPointNotFoundException(name);
                return (T)(object)Marshal.GetDelegateForFunctionPointer(p, typeof(T));
            }

            const uint LoadWithAlteredSearchPath = 0x8;

            [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
            static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);

            [DllImport("kernel32", CharSet = CharSet.Ansi, ExactSpelling = true)]
            static extern IntPtr GetProcAddress(IntPtr module, string name);
        }
    }
}
