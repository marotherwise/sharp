using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Sharp
{
    // One static verb, not a file association: the user's default editors stay intact.
    static class ExplorerMenu
    {
        const string Key = @"Software\Classes\*\shell\Sharp.OpenFile";
        const uint SHCNE_ASSOCCHANGED = 0x08000000;

        [DllImport("shell32.dll")]
        static extern void SHChangeNotify(uint change, uint flags, IntPtr item1, IntPtr item2);

        internal static bool Enabled
        {
            get
            {
                using (var command = Registry.CurrentUser.OpenSubKey(Key + @"\command"))
                    return command != null && command.GetValue("") != null;
            }
        }

        static string Filter()
        {
            var query = new StringBuilder("System.FileName:=\"Dockerfile\"");
            foreach (var type in FileType.All)
                foreach (string ext in type.Extensions)
                    query.Append(" OR System.FileExtension:=\".").Append(ext).Append('"');
            return query.ToString();
        }

        internal static void SetEnabled(bool enable)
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
            SHChangeNotify(SHCNE_ASSOCCHANGED, 0, IntPtr.Zero, IntPtr.Zero);
        }
    }
}
