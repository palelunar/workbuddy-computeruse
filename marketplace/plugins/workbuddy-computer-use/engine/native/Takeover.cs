using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace DesktopBridge
{
    internal sealed class Takeover : IDisposable
    {
        private static Takeover current;
        private readonly string message;
        private readonly Rectangle area;
        private readonly bool bottom;
        private readonly Thread thread;
        private readonly ManualResetEvent ready = new ManualResetEvent(false);
        private readonly HookCallback callback;
        private Banner notice;
        private IntPtr hook;
        private Exception startupError;
        private volatile bool stopped;

        private delegate IntPtr HookCallback(int code, IntPtr message, IntPtr data);
        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(
            int kind, HookCallback callback, IntPtr module, uint threadId);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string name);

        private sealed class Banner : Form
        {
            protected override bool ShowWithoutActivation { get { return true; } }

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams options = base.CreateParams;
                    options.ExStyle |= 0x08000080;
                    return options;
                }
            }
        }

        private Takeover(string message, Rectangle area, bool bottom)
        {
            this.message = message;
            this.area = area;
            this.bottom = bottom;
            callback = ObserveKey;
            thread = new Thread(Show);
            thread.IsBackground = true;
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        private IntPtr ObserveKey(int code, IntPtr keyMessage, IntPtr data)
        {
            if (code >= 0 && (keyMessage.ToInt64() == 0x100 || keyMessage.ToInt64() == 0x104) &&
                Marshal.ReadInt32(data) == 27 && (Marshal.ReadInt32(data, 8) & 0x10) == 0)
                stopped = true;
            return CallNextHookEx(hook, code, keyMessage, data);
        }

        private void Show()
        {
            try
            {
                Windows.UsePhysicalCoordinates();
                using (Banner form = new Banner())
                using (Font type = new Font("Segoe UI", 10, FontStyle.Regular))
                {
                    notice = form;
                    form.FormBorderStyle = FormBorderStyle.None;
                    form.TopMost = true;
                    form.ShowInTaskbar = false;
                    form.StartPosition = FormStartPosition.Manual;
                    Color ink = Color.FromArgb(246, 249, 255);
                    Color background = Color.FromArgb(30, 41, 58);
                    form.BackColor = background;
                    Size measured = TextRenderer.MeasureText(message, type);
                    int width = Math.Min(area.Width, Math.Max(260, measured.Width + 34));
                    int top = bottom ? area.Bottom - 52 : area.Top + 16;
                    form.Bounds = new Rectangle(area.Left + (area.Width - width) / 2, top, width, 36);
                    form.Controls.Add(new Label {
                        AutoEllipsis = true, Text = message, Font = type, Dock = DockStyle.Fill,
                        TextAlign = ContentAlignment.MiddleCenter, ForeColor = ink, BackColor = background
                    });
                    form.Shown += delegate {
                        hook = SetWindowsHookEx(13, callback, GetModuleHandle(null), 0);
                        if (hook == IntPtr.Zero)
                            startupError = new InvalidOperationException("DESKTOP_STOP_KEY_UNAVAILABLE");
                        ready.Set();
                        if (startupError != null) form.BeginInvoke(new Action(form.Close));
                    };
                    Application.Run(form);
                }
            }
            catch (Exception error)
            {
                startupError = error;
            }
            finally
            {
                if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
                ready.Set();
            }
        }

        internal static bool IsOpen { get { return current != null; } }

        internal static void Begin(string product, IntPtr target)
        {
            if (current != null) { Check(); return; }
            Rectangle area = Screen.FromHandle(target).WorkingArea;
            string custom = Environment.GetEnvironmentVariable("DESKTOP_BRIDGE_INDICATOR");
            string message = string.IsNullOrWhiteSpace(custom) ? product + " is using your computer" : custom;
            bool bottom = Environment.GetEnvironmentVariable("DESKTOP_BRIDGE_INDICATOR_POSITION") == "bottom";
            Takeover session = new Takeover(message + "  ·  Esc to stop", area, bottom);
            if (!session.ready.WaitOne(2500) || session.startupError != null)
            {
                session.Dispose();
                throw new InvalidOperationException("TAKEOVER_UNAVAILABLE", session.startupError);
            }
            current = session;
        }

        internal static void Check()
        {
            if (current != null && current.stopped)
                throw new OperationCanceledException("COMPUTER_USE_STOPPED_BY_USER");
        }

        internal static void End()
        {
            Takeover session = current;
            current = null;
            if (session != null) session.Dispose();
        }

        public void Dispose()
        {
            if (notice != null && notice.IsHandleCreated)
            {
                try { notice.BeginInvoke(new Action(notice.Close)); }
                catch (InvalidOperationException) { }
            }
            if (thread.Join(1200)) ready.Dispose();
        }
    }
}
