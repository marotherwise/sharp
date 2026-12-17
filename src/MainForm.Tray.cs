using System;
using System.Drawing;
using System.Windows.Forms;

namespace Sharp
{
    // Dark colours for the tray menu.
    class DarkMenu : ProfessionalColorTable
    {
        public override Color MenuItemSelected { get { return Theme.HoverPanel; } }
        public override Color MenuItemBorder { get { return Theme.HoverPanel; } }
        public override Color MenuBorder { get { return Theme.PanelBorder; } }
        public override Color ToolStripDropDownBackground { get { return Theme.Panel; } }
        public override Color ImageMarginGradientBegin { get { return Theme.Panel; } }
        public override Color ImageMarginGradientMiddle { get { return Theme.Panel; } }
        public override Color ImageMarginGradientEnd { get { return Theme.Panel; } }
        public override Color SeparatorDark { get { return Theme.Hairline; } }
        public override Color SeparatorLight { get { return Theme.Panel; } }
        public override Color MenuItemSelectedGradientBegin { get { return Theme.HoverPanel; } }
        public override Color MenuItemSelectedGradientEnd { get { return Theme.HoverPanel; } }
        public override Color MenuItemPressedGradientBegin { get { return Theme.PressBg; } }
        public override Color MenuItemPressedGradientEnd { get { return Theme.PressBg; } }
    }

    partial class MainForm
    {
        void RegisterQuickKey()
        {
            if (hotOn || !IsHandleCreated) return;
            // Ctrl+Alt+N, no auto-repeat.
            hotOn = RegisterHotKey(Handle, HotId, 0x0002 | 0x0001 | 0x4000, (uint)Keys.N);
            if (!hotOn)
                BeginInvoke(new Action(delegate { Notify("Another app uses Ctrl+Alt+N. Open Sharp from the tray instead."); }));
        }

        void UnregisterQuickKey()
        {
            if (hotOn && IsHandleCreated) UnregisterHotKey(Handle, HotId);
            hotOn = false;
        }

        void EnsureTray()
        {
            if (tray == null)
            {
                tray = new NotifyIcon();
                try { tray.Icon = new Icon(Theme.AppIcon, SystemInformation.SmallIconSize); } catch { tray.Icon = Theme.AppIcon; }
                tray.Text = "Sharp  (Ctrl+Alt+N)";
                var menu = new ContextMenuStrip();
                menu.Renderer = new ToolStripProfessionalRenderer(new DarkMenu()) { RoundedEdges = false };
                menu.BackColor = Theme.Panel;
                menu.ForeColor = Theme.Text;
                menu.Font = Theme.Ui(9f);
                menu.ShowImageMargin = false;
                menu.Items.Add("Open Sharp", null, delegate { ShowFromTray(); });
                menu.Items.Add("New note", null, delegate { ShowFromTray(); OnAdd(); });
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add("Quit", null, delegate { QuitApp(); });
                foreach (ToolStripItem it in menu.Items) it.ForeColor = Theme.Text;
                tray.ContextMenuStrip = menu;
                tray.MouseClick += delegate(object o, MouseEventArgs e) { if (e.Button == MouseButtons.Left) ShowFromTray(); };
            }
            tray.Visible = true;
        }

        void ShowFromTray()
        {
            bool hidden = !Visible;
            if (hidden) { Cloak(true); Show(); }
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            BringToFront();
            ed.Focus();
            if (hidden) Uncloak();
        }

        void HideToTray()
        {
            if (!SaveNow()) return;
            Program.SaveSettings(CurrentBounds());
            HidePopover();
            CloseFind();
            Hide();
            if (!Program.TrayHinted && tray != null)
            {
                Program.TrayHinted = true;
                Program.SaveSettings(CurrentBounds());
                tray.ShowBalloonTip(5000, "Sharp is still running", "Ctrl+Alt+N opens it from anywhere. Quit from the tray icon.", ToolTipIcon.None);
            }
        }

        void QuitApp()
        {
            quitting = true;
            if (!Visible) Show();
            Close();
        }

        // Settings switch: keep running in the tray with the quick-open key, or not.
        void ApplyBackground(bool on)
        {
            Program.Background = on;
            Program.SaveSettings(CurrentBounds());
            if (on) { EnsureTray(); RegisterQuickKey(); }
            else
            {
                UnregisterQuickKey();
                if (tray != null) tray.Visible = false;
            }
        }
    }
}
