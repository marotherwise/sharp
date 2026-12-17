using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Sharp
{
    // Two registrations share one Settings switch:
    //   * the classic per-user verb (Windows 10, and Windows 11 "Show more options");
    //   * a sparse package + native IExplorerCommand for Windows 11's main menu.
    // The package is installed per-user with Add-AppxPackage. A loose manifest is
    // used when the user has a signed package next to Sharp.exe; otherwise Windows
    // Developer Mode is required for local development registration.
    static class ExplorerMenu
    {
        const string Key = @"Software\Classes\*\shell\Sharp.OpenFile";
        const string StateKey = @"Software\Sharp\Explorer";
        const string PackageName = "Sharp.App";
        const string Clsid = "06cf0cac-3668-4945-b98f-5d2112e36dc9";
        const uint SHCNE_ASSOCCHANGED = 0x08000000;

        [DllImport("shell32.dll")]
        static extern void SHChangeNotify(uint change, uint flags, IntPtr item1, IntPtr item2);

        // Set when Windows 11 package registration could not be completed. The
        // classic verb is still registered, so Settings can keep the switch on
        // and explain how to enable the main-menu entry.
        internal static string LastWarning = "";

        internal static bool Enabled
        {
            get { return ClassicEnabled() || ModernEnabledByState(); }
        }

        static bool ClassicEnabled()
        {
            using (var command = Registry.CurrentUser.OpenSubKey(Key + @"\command"))
                return command != null && command.GetValue("") != null;
        }

        static bool ModernEnabledByState()
        {
            try
            {
                using (var state = Registry.CurrentUser.OpenSubKey(StateKey))
                    return state != null && Convert.ToInt32(state.GetValue("Modern", 0)) != 0;
            }
            catch { return false; }
        }

        static bool IsWindows11
        {
            get
            {
                var v = Environment.OSVersion.Version;
                return Environment.OSVersion.Platform == PlatformID.Win32NT &&
                    (v.Major > 10 || (v.Major == 10 && v.Build >= 22000));
            }
        }

        static string Filter()
        {
            var query = new StringBuilder("System.FileName:=\"Dockerfile\"");
            foreach (var type in FileType.All)
                foreach (string ext in type.Extensions)
                    query.Append(" OR System.FileExtension:=\"").Append('.').Append(ext).Append('"');
            return query.ToString();
        }

        static void WriteClassic(bool enable)
        {
            if (enable)
            {
                string exe = "\"" + Application.ExecutablePath + "\"";
                using (var verb = Registry.CurrentUser.CreateSubKey(Key))
                {
                    verb.SetValue("AppliesTo", Filter());
                    verb.SetValue("", "Open with Sharp");
                    verb.SetValue("Icon", exe + ",0");
                    verb.SetValue("MultiSelectModel", "Document");
                    using (var command = verb.CreateSubKey("command"))
                        command.SetValue("", exe + " \"%1\"");
                }
            }
            else Registry.CurrentUser.DeleteSubKeyTree(Key, false);
        }

        internal static void SetEnabled(bool enable)
        {
            LastWarning = "";
            if (enable)
            {
                WriteClassic(true);
                if (IsWindows11)
                {
                    string appDir;
                    try
                    {
                        RegisterModern(out appDir);
                        WriteState(appDir, true);
                    }
                    catch (Exception ex)
                    {
                        LastWarning = ModernFailureMessage(ex);
                        WriteState(Path.GetDirectoryName(Application.ExecutablePath), false);
                    }
                }
                else WriteState(Path.GetDirectoryName(Application.ExecutablePath), false);
                Notify();
                return;
            }

            bool modern = ModernEnabledByState();
            bool classic = ClassicEnabled();
            WriteClassic(false);
            bool removed = true;
            if (modern || (classic && IsWindows11))
            {
                try { UnregisterModern(); }
                catch (Exception ex)
                {
                    LastWarning = "Could not remove the Windows 11 context menu registration.\n\n" + Short(ex.Message);
                    removed = false;
                }
            }
            if (removed) DeleteState();
            else WriteState(ExistingAppDir(), true);
            Notify();
        }

        static string ExistingAppDir()
        {
            using (var state = Registry.CurrentUser.OpenSubKey(StateKey))
            {
                string dir = state == null ? null : state.GetValue("AppDir") as string;
                if (!string.IsNullOrEmpty(dir)) return dir;
            }
            return Path.GetDirectoryName(Application.ExecutablePath);
        }

        static void WriteState(string appDir, bool modern)
        {
            try
            {
                using (var state = Registry.CurrentUser.CreateSubKey(StateKey))
                {
                    if (!string.IsNullOrEmpty(appDir)) state.SetValue("AppDir", appDir);
                    state.SetValue("Modern", modern ? 1 : 0, RegistryValueKind.DWord);
                }
            }
            catch { }
        }

        static void DeleteState()
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(StateKey, false); }
            catch { }
        }

        static void Notify()
        {
            try { SHChangeNotify(SHCNE_ASSOCCHANGED, 0, IntPtr.Zero, IntPtr.Zero); }
            catch { }
        }

        static string ModernFailureMessage(Exception ex)
        {
            return "Sharp was added to File Explorer's classic menu (Show more options), but Windows 11's main " +
                "context menu could not be registered.\n\n" + Short(ex.Message) +
                "\n\nTo enable the main menu, make sure Sharp's local package certificate can be trusted, run " +
                "packaging\\Build-SharpShell.ps1 -TrustCertificate, or turn on Developer Mode in Windows Settings, " +
                "then turn Open with Sharp off and on again.";
        }

        static string Short(string text)
        {
            text = (text ?? "").Trim();
            if (text.Length > 700) text = text.Substring(0, 700) + "...";
            return text;
        }

        static string ShellRoot
        {
            get
            {
                string over = Environment.GetEnvironmentVariable("SHARP_SHELL_DIR");
                if (!string.IsNullOrEmpty(over)) return over;
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sharp", "Shell");
            }
        }

        static void RegisterModern(out string appDir)
        {
            string root = ShellRoot;
            appDir = Path.Combine(root, "App");
            string pkg = Path.Combine(root, "Package");
            Directory.CreateDirectory(appDir);
            Directory.CreateDirectory(Path.Combine(appDir, "Assets"));
            Directory.CreateDirectory(pkg);
            Directory.CreateDirectory(Path.Combine(pkg, "Assets"));

            string sourceExe = Path.GetFullPath(Application.ExecutablePath);
            string stagedExe = Path.Combine(appDir, "Sharp.exe");
            if (!SamePath(sourceExe, stagedExe)) CopyChanged(sourceExe, stagedExe);
            if (!SamePath(sourceExe, Path.Combine(pkg, "Sharp.exe"))) CopyChanged(sourceExe, Path.Combine(pkg, "Sharp.exe"));

            byte[] native = Resource("Sharp.shell.SharpMenu.dll");
            if (native == null) native = ReadFile(FindNearExe("SharpMenu.dll"));
            if (native == null || native.Length == 0)
                throw new InvalidOperationException("SharpMenu.dll was not found. Rebuild Sharp with build.cmd.");
            WriteChanged(Path.Combine(appDir, "SharpMenu.dll"), native);
            WriteChanged(Path.Combine(pkg, "SharpMenu.dll"), native);

            string manifest = ResourceText("Sharp.shell.AppxManifest.xml");
            if (manifest == null) manifest = ReadText(FindNearExe(Path.Combine("packaging", "AppxManifest.xml")));
            if (string.IsNullOrEmpty(manifest))
                throw new InvalidOperationException("AppxManifest.xml was not found. Rebuild Sharp with build.cmd.");
            manifest = SyncPackageVersion(manifest);
            string manifestPath = Path.Combine(pkg, "AppxManifest.xml");
            WriteChanged(manifestPath, Encoding.UTF8.GetBytes(manifest));

            foreach (string asset in new[] { "Square44x44Logo.png", "Square150x150Logo.png", "StoreLogo.png" })
            {
                byte[] bytes = Resource("Sharp.shell." + asset);
                if (bytes == null) bytes = ReadFile(FindNearExe(Path.Combine("packaging", "Assets", asset)));
                if (bytes == null)
                    throw new InvalidOperationException("Package asset " + asset + " was not found.");
                WriteChanged(Path.Combine(appDir, "Assets", asset), bytes);
                // The package root is separate from the external location. Keeping
                // the same assets there also lets loose registration validate cleanly.
                WriteChanged(Path.Combine(pkg, "Assets", asset), bytes);
            }

            string script = Path.Combine(root, "register-shell.ps1");
            WriteChanged(script, Encoding.UTF8.GetBytes(RegisterScript));
            string certificate;
            string msix = FindSignedPackage(out certificate);
            RunPowerShell(script, new[] {
                "-Manifest", manifestPath, "-ExternalLocation", appDir,
                "-Msix", msix ?? "", "-Certificate", certificate ?? ""
            });
        }

        static string SyncPackageVersion(string manifest)
        {
            string version = Program.Version ?? "";
            string[] parts = version.Split('.');
            if (parts.Length != 3) return manifest;
            try
            {
                foreach (string part in parts) int.Parse(part);
            }
            catch { return manifest; }
            return Regex.Replace(manifest, "(<Identity\\b[^>]*\\bVersion=\")[^\"]+(\")",
                delegate(Match m) { return m.Groups[1].Value + version + ".0" + m.Groups[2].Value; });
        }

        static string FindSignedPackage(out string certificate)
        {
            certificate = null;
            byte[] bundled = Resource("Sharp.shell.Sharp.Sparse.msix");
            byte[] bundledCert = Resource("Sharp.shell.Sharp.Sparse.cer");
            if (bundled != null)
            {
                string dir = ShellRoot;
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, "Sharp.Sparse.msix");
                WriteChanged(path, bundled);
                if (bundledCert != null)
                {
                    string cer = Path.Combine(dir, "Sharp.Sparse.cer");
                    WriteChanged(cer, bundledCert);
                    certificate = cer;
                }
                return path;
            }

            string exeDir = Path.GetDirectoryName(Application.ExecutablePath) ?? "";
            string[] candidates =
            {
                Path.Combine(exeDir, "Sharp.Sparse.msix"),
                Path.Combine(exeDir, "packaging", "Sharp.Sparse.msix"),
                Path.Combine(Environment.CurrentDirectory, "packaging", "Sharp.Sparse.msix"),
                Path.Combine(ShellRoot, "Sharp.Sparse.msix")
            };
            foreach (string path in candidates)
            {
                if (!File.Exists(path)) continue;
                string cer = Path.ChangeExtension(path, ".cer");
                if (!File.Exists(cer))
                {
                    string sameDir = Path.Combine(Path.GetDirectoryName(path) ?? "", "Sharp.Sparse.cer");
                    if (File.Exists(sameDir)) cer = sameDir;
                }
                if (File.Exists(cer)) certificate = cer;
                return path;
            }
            return null;
        }

        static void UnregisterModern()
        {
            string root = ShellRoot;
            Directory.CreateDirectory(root);
            string script = Path.Combine(root, "unregister-shell.ps1");
            WriteChanged(script, Encoding.UTF8.GetBytes(UnregisterScript));
            RunPowerShell(script, new[] { "-PackageName", PackageName });
        }

        const string RegisterScript =
            "param([string]$Manifest, [string]$ExternalLocation, [string]$Msix, [string]$Certificate)\r\n" +
            "$ErrorActionPreference = 'Stop'\r\n" +
            "if ($Certificate -and (Test-Path -LiteralPath $Certificate)) {\r\n" +
            "  try {\r\n" +
            "    $cert = New-Object -TypeName System.Security.Cryptography.X509Certificates.X509Certificate2 -ArgumentList $Certificate\r\n" +
            "    $store = New-Object -TypeName System.Security.Cryptography.X509Certificates.X509Store -ArgumentList ([System.Security.Cryptography.X509Certificates.StoreName]::TrustedPeople), ([System.Security.Cryptography.X509Certificates.StoreLocation]::CurrentUser)\r\n" +
            "    $store.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)\r\n" +
            "    try {\r\n" +
            "      $trusted = $false\r\n" +
            "      foreach ($item in $store.Certificates) { if ($item.Thumbprint -eq $cert.Thumbprint) { $trusted = $true; break } }\r\n" +
            "      if (-not $trusted) { $store.Add($cert) }\r\n" +
            "    } finally { $store.Close() }\r\n" +
            "  } catch { Write-Warning ('Could not trust package certificate: ' + $_.Exception.Message) }\r\n" +
            "}\r\n" +
            "function Add-SharpPackage {\r\n" +
            "  $signedError = $null\r\n" +
            "  if ($Msix -and (Test-Path -LiteralPath $Msix)) {\r\n" +
            "    try { Add-AppxPackage -Path $Msix -ExternalLocation $ExternalLocation -ForceUpdateFromAnyVersion -ErrorAction Stop; return }\r\n" +
            "    catch { $signedError = $_ }\r\n" +
            "  }\r\n" +
            "  try {\r\n" +
            "    Add-AppxPackage -Path $Manifest -Register -ExternalLocation $ExternalLocation -ForceUpdateFromAnyVersion -ErrorAction Stop\r\n" +
            "  } catch {\r\n" +
            "    if ($signedError) { throw (\"Signed package: \" + $signedError.Exception.Message + \"`nLoose package: \" + $_.Exception.Message) }\r\n" +
            "    throw\r\n" +
            "  }\r\n" +
            "}\r\n" +
            "try { Add-SharpPackage }\r\n" +
            "catch {\r\n" +
            "  $first = $_\r\n" +
            "  $existing = Get-AppxPackage -Name '" + PackageName + "' -ErrorAction SilentlyContinue\r\n" +
            "  if ($existing -and (([string]$first.Exception.Message) -match '0x80073CFB|already installed|already exists|conflict')) {\r\n" +
            "    $existing | Remove-AppxPackage -ErrorAction SilentlyContinue\r\n" +
            "    try { Add-SharpPackage }\r\n" +
            "    catch { Write-Error $_; exit 1 }\r\n" +
            "  } else {\r\n" +
            "    Write-Error $first; exit 1\r\n" +
            "  }\r\n" +
            "}\r\n";

        const string UnregisterScript =
            "param([string]$PackageName)\r\n" +
            "$ErrorActionPreference = 'Stop'\r\n" +
            "try {\r\n" +
            "  Get-AppxPackage -Name $PackageName -ErrorAction SilentlyContinue | Remove-AppxPackage -ErrorAction Stop\r\n" +
            "} catch { Write-Error $_; exit 1 }\r\n";

        static void RunPowerShell(string script, string[] args)
        {
            string ps = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            if (!File.Exists(ps)) ps = "powershell.exe";
            var command = new StringBuilder();
            command.Append("-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File ");
            command.Append(Quote(script));
            foreach (string arg in args) command.Append(' ').Append(Quote(arg));
            var psi = new ProcessStartInfo
            {
                FileName = ps,
                Arguments = command.ToString(),
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            var output = new StringBuilder();
            var error = new StringBuilder();
            using (var p = new Process { StartInfo = psi })
            {
                p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e)
                {
                    if (e.Data != null) { lock (output) output.AppendLine(e.Data); }
                };
                p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
                {
                    if (e.Data != null) { lock (error) error.AppendLine(e.Data); }
                };
                try { p.Start(); }
                catch (Exception ex) { throw new InvalidOperationException("Could not start PowerShell: " + ex.Message, ex); }
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                if (!p.WaitForExit(45000))
                {
                    try { p.Kill(); } catch { }
                    try { p.WaitForExit(2000); } catch { }
                    throw new InvalidOperationException("Windows did not finish registering the context menu.");
                }
                p.WaitForExit();   // drain the async output readers
                string err = error.ToString().Trim();
                string text = output.ToString().Trim();
                if (p.ExitCode != 0)
                {
                    string detail = err.Length > 0 ? err : text;
                    if (detail.Length == 0) detail = "PowerShell exited with code " + p.ExitCode + ".";
                    throw new InvalidOperationException(detail);
                }
            }
        }

        static string Quote(string value)
        {
            if (value == null) value = "";
            if (value.Length > 0 && value.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return value;
            var sb = new StringBuilder("\"");
            int slashes = 0;
            foreach (char c in value)
            {
                if (c == '\\') { slashes++; continue; }
                if (c == '"')
                {
                    sb.Append('\\', slashes * 2 + 1);
                    slashes = 0;
                    sb.Append('"');
                    continue;
                }
                sb.Append('\\', slashes);
                slashes = 0;
                sb.Append(c);
            }
            sb.Append('\\', slashes * 2);
            sb.Append('"');
            return sb.ToString();
        }

        static byte[] Resource(string name)
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            {
                if (stream == null) return null;
                using (var memory = new MemoryStream())
                {
                    stream.CopyTo(memory);
                    return memory.ToArray();
                }
            }
        }

        static string ResourceText(string name)
        {
            byte[] b = Resource(name);
            return b == null ? null : Encoding.UTF8.GetString(b);
        }

        static byte[] ReadFile(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            return File.ReadAllBytes(path);
        }

        static string ReadText(string path)
        {
            byte[] b = ReadFile(path);
            return b == null ? null : Encoding.UTF8.GetString(b);
        }

        static string FindNearExe(string relative)
        {
            relative = relative.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
            string exeDir = Path.GetDirectoryName(Application.ExecutablePath) ?? "";
            string[] candidates =
            {
                Path.Combine(exeDir, relative),
                Path.Combine(exeDir, "..", relative),
                Path.Combine(Environment.CurrentDirectory, relative)
            };
            foreach (string path in candidates)
                if (File.Exists(path)) return path;
            return null;
        }

        static bool SamePath(string a, string b)
        {
            try
            {
                return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        static void CopyChanged(string source, string destination)
        {
            byte[] bytes = File.ReadAllBytes(source);
            WriteChanged(destination, bytes);
        }

        static void WriteChanged(string destination, byte[] bytes)
        {
            if (File.Exists(destination))
            {
                var current = File.ReadAllBytes(destination);
                if (current.Length == bytes.Length && Equal(current, bytes)) return;
            }
            string dir = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temp, bytes);
                if (File.Exists(destination)) File.Replace(temp, destination, null);
                else File.Move(temp, destination);
            }
            finally
            {
                if (File.Exists(temp)) { try { File.Delete(temp); } catch { } }
            }
        }

        static bool Equal(byte[] a, byte[] b)
        {
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }
    }
}
