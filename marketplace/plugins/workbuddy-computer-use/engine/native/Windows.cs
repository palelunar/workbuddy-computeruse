using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace DesktopBridge
{
    internal static class Windows
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct WindowRect
        {
            public int Left, Top, Right, Bottom;
            public Rectangle ToRectangle() { return Rectangle.FromLTRB(Left, Top, Right, Bottom); }
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Position
        {
            public int X, Y;
            public Position(Point point) { X = point.X; Y = point.Y; }
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        internal delegate bool WindowVisitor(IntPtr window, IntPtr state);

        [DllImport("user32.dll")] internal static extern bool EnumWindows(WindowVisitor visitor, IntPtr state);
        [DllImport("user32.dll")] internal static extern bool IsWindow(IntPtr window);
        [DllImport("user32.dll")] internal static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] internal static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] internal static extern bool ShowWindowAsync(IntPtr window, int command);
        [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int GetWindowText(IntPtr window, StringBuilder text, int capacity);
        [DllImport("user32.dll")] internal static extern bool GetWindowRect(IntPtr window, out WindowRect rectangle);
        [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] internal static extern IntPtr GetAncestor(IntPtr window, uint mode);
        [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] internal static extern bool GetCursorPos(out Position position);
        [DllImport("user32.dll")] internal static extern IntPtr WindowFromPoint(Position position);
        [DllImport("user32.dll")] internal static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")] internal static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] internal static extern bool PrintWindow(IntPtr window, IntPtr device, uint flags);
        [DllImport("user32.dll")] internal static extern IntPtr SetThreadDpiAwarenessContext(IntPtr awareness);
        [DllImport("user32.dll")] private static extern int GetDoubleClickTime();

        [StructLayout(LayoutKind.Sequential)]
        private struct Mouse
        {
            public int X, Y;
            public uint Data, Flags, Time;
            public UIntPtr Extra;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Key
        {
            public ushort VirtualKey, Scan;
            public uint Flags, Time;
            public UIntPtr Extra;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct EventData
        {
            [FieldOffset(0)] public Mouse Mouse;
            [FieldOffset(0)] public Key Key;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct InputEvent
        {
            public uint Kind;
            public EventData Data;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint count, InputEvent[] events, int size);

        internal static void UsePhysicalCoordinates()
        {
            try { SetThreadDpiAwarenessContext(new IntPtr(-4)); }
            catch (EntryPointNotFoundException) { }
        }

        internal static uint ProcessId(IntPtr window)
        {
            uint process;
            GetWindowThreadProcessId(window, out process);
            return process;
        }

        internal static string Title(IntPtr window)
        {
            StringBuilder title = new StringBuilder(1024);
            GetWindowText(window, title, title.Capacity);
            return title.ToString();
        }

        internal static Rectangle Bounds(IntPtr window)
        {
            WindowRect bounds;
            if (!GetWindowRect(window, out bounds)) throw new InvalidOperationException("WINDOW_UNAVAILABLE");
            return bounds.ToRectangle();
        }

        internal static void Activate(IntPtr window)
        {
            if (IsIconic(window)) ShowWindowAsync(window, 9);
            if (GetForegroundWindow() != window) SetForegroundWindow(window);
            for (int attempt = 0; attempt < 12; attempt++)
            {
                if (GetForegroundWindow() == window) return;
                Thread.Sleep(25);
            }
            throw new InvalidOperationException("TARGET_NOT_FOREGROUND: switch to the selected window first");
        }

        internal static void ConfirmPoint(IntPtr window, Point point)
        {
            if (GetForegroundWindow() != window || !Bounds(window).Contains(point) ||
                GetAncestor(WindowFromPoint(new Position(point)), 2) != window)
                throw new InvalidOperationException("POINT_OUTSIDE_TARGET: observe the selected window again");
        }

        private static void Inject(InputEvent[] events)
        {
            if (SendInput((uint)events.Length, events, Marshal.SizeOf(typeof(InputEvent))) != events.Length)
                throw new InvalidOperationException("INPUT_BLOCKED: Windows did not accept all input events");
        }

        private static InputEvent Keyboard(ushort key, ushort scan, uint flags)
        {
            return new InputEvent { Kind = 1, Data = new EventData { Key = new Key {
                VirtualKey = key, Scan = scan, Flags = flags
            } } };
        }

        private static InputEvent MouseEvent(uint flags, uint data)
        {
            return new InputEvent { Data = new EventData { Mouse = new Mouse { Flags = flags, Data = data } } };
        }

        private static InputEvent MoveEvent(Point point)
        {
            Rectangle desktop = SystemInformation.VirtualScreen;
            if (desktop.Width < 2 || desktop.Height < 2 || !desktop.Contains(point))
                throw new InvalidOperationException("POINT_OUTSIDE_DESKTOP");
            return new InputEvent { Data = new EventData { Mouse = new Mouse {
                X = (int)Math.Round((point.X - desktop.Left) * 65535.0 / (desktop.Width - 1)),
                Y = (int)Math.Round((point.Y - desktop.Top) * 65535.0 / (desktop.Height - 1)),
                Flags = 0xc001
            } } };
        }

        internal static void UnicodeText(IntPtr window, string text)
        {
            if (text.Length > 16000) throw new ArgumentException("TEXT_TOO_LONG");
            for (int start = 0; start < text.Length;)
            {
                Takeover.Check();
                if (GetForegroundWindow() != window) throw new InvalidOperationException("TARGET_LOST_FOCUS");
                int end = Math.Min(start + 64, text.Length);
                if (end < text.Length && char.IsHighSurrogate(text[end - 1])) end++;
                List<InputEvent> events = new List<InputEvent>();
                for (; start < end; start++)
                {
                    char character = text[start];
                    if (character == '\r' && start + 1 < text.Length && text[start + 1] == '\n') continue;
                    if (character == '\r' || character == '\n')
                    {
                        events.Add(Keyboard(13, 0, 0));
                        events.Add(Keyboard(13, 0, 2));
                    }
                    else
                    {
                        events.Add(Keyboard(0, character, 4));
                        events.Add(Keyboard(0, character, 6));
                    }
                }
                if (events.Count != 0) Inject(events.ToArray());
            }
        }

        internal static void Shortcut(IntPtr window, IList<ushort> keys)
        {
            Takeover.Check();
            if (GetForegroundWindow() != window) throw new InvalidOperationException("TARGET_LOST_FOCUS");
            InputEvent[] events = new InputEvent[keys.Count * 2];
            for (int index = 0; index < keys.Count; index++)
            {
                ushort key = keys[index];
                uint extended = (key >= 0x21 && key <= 0x2e) ? 1u : 0u;
                events[index] = Keyboard(key, 0, extended);
                events[events.Length - index - 1] = Keyboard(key, 0, extended | 2);
            }
            try { Inject(events); }
            catch
            {
                InputEvent[] release = new InputEvent[keys.Count];
                Array.Copy(events, keys.Count, release, 0, keys.Count);
                SendInput((uint)release.Length, release, Marshal.SizeOf(typeof(InputEvent)));
                throw;
            }
        }

        internal static void Move(IntPtr window, Point point)
        {
            Takeover.Check();
            ConfirmPoint(window, point);
            Inject(new [] { MoveEvent(point) });
        }

        internal static void Click(IntPtr window, Point point, string button, bool twice)
        {
            uint down = button == "right" ? 8u : button == "middle" ? 32u : 2u;
            uint up = down << 1;
            Move(window, point);
            try
            {
                ConfirmPoint(window, point);
                Takeover.Check();
                Inject(new [] { MouseEvent(down, 0), MouseEvent(up, 0) });
                if (twice)
                {
                    Thread.Sleep(Math.Min(75, GetDoubleClickTime() / 2));
                    ConfirmPoint(window, point);
                    Takeover.Check();
                    Inject(new [] { MouseEvent(down, 0), MouseEvent(up, 0) });
                }
            }
            catch
            {
                SendInput(1, new [] { MouseEvent(up, 0) }, Marshal.SizeOf(typeof(InputEvent)));
                throw;
            }
        }

        internal static void Wheel(IntPtr window, Point point, int delta, bool sideways)
        {
            Move(window, point);
            ConfirmPoint(window, point);
            Takeover.Check();
            Inject(new [] { MouseEvent(sideways ? 0x1000u : 0x800u, unchecked((uint)delta)) });
        }

        internal static void Drag(IntPtr window, IList<Point> path, string button)
        {
            foreach (Point point in path) ConfirmPoint(window, point);
            Move(window, path[0]);
            uint down = button == "right" ? 8u : button == "middle" ? 32u : 2u;
            uint up = down << 1;
            try
            {
                Takeover.Check();
                Inject(new [] { MouseEvent(down, 0) });
                for (int part = 1; part < path.Count; part++)
                {
                    Point start = path[part - 1];
                    Point end = path[part];
                    int count = Math.Max(1, Math.Min(12, Math.Max(Math.Abs(end.X - start.X), Math.Abs(end.Y - start.Y)) / 24));
                    for (int step = 1; step <= count; step++)
                    {
                        Move(window, new Point(start.X + (end.X - start.X) * step / count,
                                               start.Y + (end.Y - start.Y) * step / count));
                        Thread.Sleep(12);
                    }
                }
            }
            finally
            {
                SendInput(1, new [] { MouseEvent(up, 0) }, Marshal.SizeOf(typeof(InputEvent)));
            }
        }
    }
}
