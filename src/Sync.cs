using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace Sharp
{
    // Runs git/gh without a shell, captures output, never handles tokens.
    static class Sync
    {
        const string GitExe = @"C:\Program Files\Git\cmd\git.exe";
        const string GhExe = @"C:\Program Files\GitHub CLI\gh.exe";
        const string BackupReadme =
            "# Sharp Notes Backup\n\n" +
            "Your notes are saved as plain Markdown in [notes/](notes/). " +
            "Open a note here on GitHub, or choose **Code > Download ZIP** " +
            "to keep a local copy. You don't need Sharp to read them.\n";

        internal class Out
        {
            internal int Exit;
            internal string Text = "";
            internal string Stdout = "", Stderr = "";
            internal bool TimedOut;
        }

        internal class Gh
        {
            internal string GitPath;
            internal string GhPath;
            internal string Login;
            internal string Error;
            internal bool Ready { get { return GitPath != null && GhPath != null && Login != null; } }
        }

        internal class Result
        {
            internal bool Ok;
            internal string Message = "";
            internal string Url = "";
        }

        internal static string Find(string exe, string fallback)
        {
            try
            {
                if (!string.IsNullOrEmpty(fallback) && File.Exists(fallback)) return fallback;
                string path = Environment.GetEnvironmentVariable("PATH") ?? "";
                foreach (var raw in path.Split(';'))
                {
                    string dir = raw.Trim();
                    if (dir.Length == 0) continue;
                    try
                    {
                        string p = Path.Combine(dir, exe);
                        if (File.Exists(p)) return p;
                    }
                    catch { }
                }
            }
            catch { }
            return null;
        }

        static string Quote(string a)
        {
            if (a.Length == 0) return "\"\"";
            if (a.IndexOfAny(new char[] { ' ', '\t', '"', '\n', '\v' }) < 0) return a;
            var sb = new StringBuilder("\"");
            int bs = 0;
            foreach (char c in a)
            {
                if (c == '\\') { bs++; continue; }
                if (c == '"') { sb.Append('\\', bs * 2 + 1).Append('"'); bs = 0; continue; }
                sb.Append('\\', bs).Append(c);
                bs = 0;
            }
            sb.Append('\\', bs * 2).Append('"');
            return sb.ToString();
        }

        internal static Out Run(string exe, string workDir, int timeoutMs, params string[] args)
        {
            var outSb = new StringBuilder();
            var errSb = new StringBuilder();
            var psi = new ProcessStartInfo();
            psi.FileName = exe;
            var a = new StringBuilder();
            for (int i = 0; i < args.Length; i++)
            {
                if (i > 0) a.Append(' ');
                a.Append(Quote(args[i]));
            }
            psi.Arguments = a.ToString();
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            if (!string.IsNullOrEmpty(workDir)) psi.WorkingDirectory = workDir;
            try { psi.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0"; } catch { }
            try
            {
                string home = Environment.GetEnvironmentVariable("HOME");
                if (string.IsNullOrEmpty(home))
                {
                    string up = Environment.GetEnvironmentVariable("USERPROFILE");
                    if (!string.IsNullOrEmpty(up)) psi.EnvironmentVariables["HOME"] = up;
                }
            }
            catch { }

            using (var p = new Process { StartInfo = psi })
            {
                p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e)
                {
                    if (e.Data != null) outSb.AppendLine(e.Data);
                };
                p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
                {
                    if (e.Data != null) errSb.AppendLine(e.Data);
                };
                try { p.Start(); }
                catch (Exception ex) { return new Out { Exit = -1, Text = ex.Message }; }
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                if (!p.WaitForExit(timeoutMs))
                {
                    try { p.Kill(); } catch { }
                    try { p.WaitForExit(2000); } catch { }
                    return new Out { Exit = -2, Text = "Timed out after " + (timeoutMs / 1000) + "s", TimedOut = true };
                }
                p.WaitForExit();   // drain both async readers before inspecting their buffers
                string stdout = outSb.ToString().Trim(), stderr = errSb.ToString().Trim();
                string text = stderr.Length == 0 ? stdout : stdout.Length == 0 ? stderr : stdout + "\n" + stderr;
                return new Out { Exit = p.ExitCode, Stdout = stdout, Stderr = stderr, Text = text };
            }
        }

        internal static Gh Probe()
        {
            var g = new Gh();
            g.GitPath = Find("git.exe", GitExe);
            g.GhPath = Find("gh.exe", GhExe);
            if (g.GitPath == null && g.GhPath == null) { g.Error = "git and GitHub CLI not found"; return g; }
            if (g.GitPath == null) { g.Error = "git not found"; return g; }
            if (g.GhPath == null) { g.Error = "GitHub CLI not found"; return g; }
            var st = Run(g.GhPath, null, 20000, "auth", "status");
            if (st.Exit != 0)
            {
                g.Error = st.TimedOut ? "GitHub CLI did not respond" : "Not signed in \u2014 run: gh auth login";
                return g;
            }
            var m = Regex.Match(st.Text, @"(?:account|Logged in to \S+ as)\s+([A-Za-z0-9._-]+)", RegexOptions.IgnoreCase);
            if (!m.Success) m = Regex.Match(st.Text, @"\bas\s+([A-Za-z0-9._-]+)", RegexOptions.IgnoreCase);
            if (!m.Success) { g.Error = "Signed in, but the account name could not be read"; return g; }
            g.Login = m.Groups[1].Value;
            return g;
        }

        static string Fmt(string op, Out o)
        {
            string t = (o.Text ?? "").Trim();
            if (t.Length == 0) return op + " failed (exit " + o.Exit + ")";
            if (t.Length > 500) t = t.Substring(0, 500) + "\u2026";
            return t;
        }

        static void WriteIfMissing(string path, string text)
        {
            try
            {
                if (!File.Exists(path)) File.WriteAllText(path, text, new UTF8Encoding(false));
            }
            catch { }
        }

        internal static Result Push(Gh g, string repo, bool priv, Action<string> step)
        {
            // Keep each target's working copy and history separate.
            string root = Path.Combine(Program.DataDir, "sync-repos");
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                byte[] key = sha.ComputeHash(Encoding.UTF8.GetBytes((g.Login + "/" + repo).ToLowerInvariant()));
                root = Path.Combine(root, BitConverter.ToString(key).Replace("-", ""));
            }
            string notesDst = Path.Combine(root, "notes");
            string mediaDst = Path.Combine(root, "media");
            try
            {
                Directory.CreateDirectory(root);
                Directory.CreateDirectory(notesDst);
                Directory.CreateDirectory(mediaDst);
            }
            catch (Exception ex) { return Fail("Cannot create the sync folder: " + ex.Message); }

            step("Copying notes\u2026");
            int count = 0;
            try
            {
                foreach (var f in Directory.GetFiles(notesDst)) File.Delete(f);
                foreach (var f in Directory.GetFiles(mediaDst)) File.Delete(f);
                foreach (var f in Directory.GetFiles(Program.NotesDir, "*.md"))
                {
                    File.Copy(f, Path.Combine(notesDst, Path.GetFileName(f)), true);
                    count++;
                }
                if (Directory.Exists(Media.Dir))
                    foreach (var f in Directory.GetFiles(Media.Dir))
                        File.Copy(f, Path.Combine(mediaDst, Path.GetFileName(f)), true);
            }
            catch (Exception ex) { return Fail("Cannot copy notes: " + ex.Message); }

            WriteIfMissing(Path.Combine(root, ".gitignore"), "Thumbs.db\ndesktop.ini\n.DS_Store\n*~\n");

            step("Getting the backup ready\u2026");
            if (!Directory.Exists(Path.Combine(root, ".git")))
            {
                var init = Run(g.GitPath, root, 60000, "init", "-b", "main");
                if (init.Exit != 0) return Fail(Fmt("git init", init));
            }
            if (Run(g.GitPath, root, 20000, "config", "--get", "user.name").Stdout.Length == 0)
                Run(g.GitPath, root, 20000, "config", "user.name", g.Login);
            if (Run(g.GitPath, root, 20000, "config", "--get", "user.email").Stdout.Length == 0)
                Run(g.GitPath, root, 20000, "config", "user.email", g.Login + "@users.noreply.github.com");
            Run(g.GitPath, root, 20000, "config", "credential.helper", "!gh auth git-credential");

            // The remote must be the repository named in Settings. After a rename the old
            // origin is dropped so the new name is created (or attached) instead of
            // silently pushing to the previous repository.
            string slug = g.Login + "/" + repo;
            var origin = Run(g.GitPath, root, 20000, "remote", "get-url", "origin");
            bool hasOrigin = origin.Exit == 0 && origin.Stdout.Length > 0;
            if (hasOrigin && !SameRepo(origin.Stdout, slug))
            {
                var rm = Run(g.GitPath, root, 20000, "remote", "remove", "origin");
                if (rm.Exit != 0) return Fail(Fmt("git remote remove", rm));
                hasOrigin = false;
            }
            if (!hasOrigin)
            {
                step("Creating your GitHub backup\u2026");
                var create = Run(g.GhPath, root, 120000, "repo", "create", repo,
                    priv ? "--private" : "--public", "--source=" + root, "--remote=origin");
                if (create.Exit != 0)
                {
                    var view = Run(g.GhPath, root, 60000, "repo", "view", slug);
                    if (view.Exit != 0) return Fail(Fmt("gh repo create", create));
                    var addRemote = Run(g.GitPath, root, 20000, "remote", "add", "origin",
                        "https://github.com/" + slug + ".git");
                    if (addRemote.Exit != 0 && addRemote.Text.IndexOf("already exists", StringComparison.OrdinalIgnoreCase) < 0)
                        return Fail(Fmt("git remote add", addRemote));
                }
            }

            // Never make an existing repository public or upload when privacy cannot be verified.
            var vis = Run(g.GhPath, root, 60000, "repo", "view", slug, "--json", "visibility", "-q", ".visibility");
            if (vis.Exit != 0) return Fail(Fmt("Verify repository visibility", vis));
            string want = priv ? "PRIVATE" : "PUBLIC";
            if (!string.Equals(vis.Stdout, want, StringComparison.OrdinalIgnoreCase))
                return Fail("Your Private setting does not match GitHub. No notes were sent.");

            step("Checking the backup on GitHub\u2026");
            var fetch = Run(g.GitPath, root, 120000, "fetch", "origin");
            if (fetch.Exit != 0) return Fail(Fmt("git fetch", fetch));
            var tip = Run(g.GitPath, root, 20000, "rev-parse", "--verify", "--quiet", "refs/remotes/origin/main");
            string remoteTip = tip.Exit == 0 ? tip.Stdout : "";
            if (remoteTip.Length > 0 &&
                Run(g.GitPath, root, 20000, "merge-base", "--is-ancestor", remoteTip, "HEAD").Exit != 0)
                return Fail("This GitHub backup already has changes Sharp does not have. No notes were overwritten.");

            // Add a guide on the first backup only; leave later README edits alone.
            if (remoteTip.Length == 0)
                WriteIfMissing(Path.Combine(root, "README.md"), BackupReadme);

            step("Getting notes ready to upload\u2026");
            var add = Run(g.GitPath, root, 120000, "add", "-A");
            if (add.Exit != 0) return Fail(Fmt("git add", add));

            var st = Run(g.GitPath, root, 60000, "status", "--porcelain");
            if (st.Exit != 0) return Fail(Fmt("git status", st));
            if (st.Stdout.Length > 0)
            {
                step("Saving changes for the backup\u2026");
                var commit = Run(g.GitPath, root, 60000, "commit", "-m",
                    "notes: sync " + DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
                if (commit.Exit != 0) return Fail(Fmt("git commit", commit));
            }

            // Compare the commit actually being pushed with what the remote had before.
            var head = Run(g.GitPath, root, 20000, "rev-parse", "--verify", "HEAD");
            if (head.Exit != 0 || head.Stdout.Length == 0) return Fail(Fmt("git rev-parse", head));
            bool upToDate = head.Stdout == remoteTip;

            step("Sending notes to GitHub\u2026");
            var push = Run(g.GitPath, root, 120000, "push", "-u", "origin", "main");
            if (push.Exit != 0) return Fail(Fmt("git push", push));

            var ok = new Result();
            ok.Ok = true;
            ok.Url = "https://github.com/" + g.Login + "/" + repo;
            ok.Message = upToDate ? "Already up to date" : "Backed up " + count + (count == 1 ? " note" : " notes");
            return ok;
        }

        // True when a remote URL (https or ssh form) points at owner/name on GitHub.
        static bool SameRepo(string url, string slug)
        {
            var m = Regex.Match(url, @"github\.com[:/]+([^/\s]+)/([^/\s]+?)(?:\.git)?/?$", RegexOptions.IgnoreCase);
            if (!m.Success) return false;
            return string.Equals(m.Groups[1].Value + "/" + m.Groups[2].Value, slug, StringComparison.OrdinalIgnoreCase);
        }

        static Result Fail(string message)
        {
            return new Result { Ok = false, Message = message };
        }
    }
}
