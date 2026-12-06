using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Automation;
using System.Windows.Forms;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace DesktopBridge
{
    public static class Desktop
    {
        private const uint WM_CLOSE = 0x10;
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 32000000 };
        private static readonly TreeWalker ControlTree = TreeWalker.ControlViewWalker;
        private static readonly Dictionary<string, Observed> Index = new Dictionary<string, Observed>();

        private static Capture lastCapture;

        private sealed class Capture
        {
            public string Id;
            public IntPtr Window;
            public uint ProcessId;
            public Rectangle Bounds;
            public Size Pixels;
        }

        private sealed class Observed
        {
            public IntPtr Window;
            public uint Process;
            public AutomationElement Element;
        }

        private sealed class Observation
        {
            public string Id;
            public Map Properties;
            public List<Map> Children = new List<Map>();
        }

        private static Map Object(params object[] pairs)
        {
            Map result = new Map(StringComparer.Ordinal);
            for (int index = 0; index < pairs.Length; index += 2)
                result.Add((string)pairs[index], pairs[index + 1]);
            return result;
        }

        private static object Field(Map args, string key)
        {
            object value;
            return args.TryGetValue(key, out value) ? value : null;
        }

        private static string Text(Map args, string key, string fallback = "")
        {
            object value = Field(args, key);
            return value == null ? fallback : Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        private static int Number(Map args, string key, int fallback = 0)
        {
            object value = Field(args, key);
            return value == null ? fallback : Convert.ToInt32(value, CultureInfo.InvariantCulture);
        }

        private static bool Flag(Map args, string key, bool fallback = false)
        {
            object value = Field(args, key);
            return value == null ? fallback : Convert.ToBoolean(value, CultureInfo.InvariantCulture);
        }

        private static Map RectangleData(Rectangle bounds)
        {
            return Object("x", bounds.X, "y", bounds.Y, "width", bounds.Width, "height", bounds.Height);
        }

        private static Rectangle ElementBounds(AutomationElement element)
        {
            System.Windows.Rect rect = element.Current.BoundingRectangle;
            if (rect.IsEmpty || double.IsInfinity(rect.X) || double.IsInfinity(rect.Y) ||
                rect.Width > 65536 || rect.Height > 65536) return Rectangle.Empty;
            return Rectangle.FromLTRB((int)Math.Floor(rect.Left), (int)Math.Floor(rect.Top),
                                       (int)Math.Ceiling(rect.Right), (int)Math.Ceiling(rect.Bottom));
        }

        private static Map WindowData(IntPtr window)
        {
            if (window == IntPtr.Zero || !Windows.IsWindow(window)) return null;
            return Object("nativeWindowHandle", "0x" + window.ToInt64().ToString("X", CultureInfo.InvariantCulture),
                          "processId", Windows.ProcessId(window), "name", Windows.Title(window),
                          "bounds", RectangleData(Windows.Bounds(window)), "minimized", Windows.IsIconic(window),
                          "foreground", Windows.GetForegroundWindow() == window);
        }

        private static Map Health()
        {
            List<Map> displays = new List<Map>();
            foreach (Screen display in Screen.AllScreens)
                displays.Add(Object("device", display.DeviceName, "primary", display.Primary,
                                    "bounds", RectangleData(display.Bounds), "workingArea", RectangleData(display.WorkingArea)));
            Windows.Position position;
            Map cursor = Windows.GetCursorPos(out position) ? Object("x", position.X, "y", position.Y) : null;
            return Object("ok", true, "uiAutomation", true, "interactiveDesktop", cursor != null, "cursor", cursor,
                          "displays", displays, "activeWindow", WindowData(Windows.GetForegroundWindow()));
        }

        private static Map ListWindows(Map args)
        {
            string query = Text(args, "query");
            int max = Math.Max(1, Math.Min(200, Number(args, "maxWindows", 80)));
            List<Map> found = new List<Map>();
            Windows.EnumWindows(delegate(IntPtr window, IntPtr state) {
                if (!Windows.IsWindowVisible(window)) return true;
                string title = Windows.Title(window);
                if (title.Length == 0 || title.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) return true;
                try { Map data = WindowData(window); if (data != null) found.Add(data); }
                catch (InvalidOperationException) { }
                return found.Count < max;
            }, IntPtr.Zero);
            return Object("ok", true, "windows", found);
        }

        private static IntPtr Target(Map args)
        {
            string handle = Text(args, "nativeWindowHandle");
            long number;
            bool parsed = handle.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? long.TryParse(handle.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out number)
                : long.TryParse(handle, NumberStyles.None, CultureInfo.InvariantCulture, out number);
            int process = Number(args, "processId");
            if (!parsed || number <= 0 || process <= 0) throw new ArgumentException("WINDOW_HANDLE_AND_PID_REQUIRED");
            IntPtr window = new IntPtr(number);
            if (!Windows.IsWindow(window) || Windows.GetAncestor(window, 2) != window ||
                Windows.ProcessId(window) != (uint)process)
                throw new InvalidOperationException("TARGET_WINDOW_CHANGED: enumerate windows again");
            string title = Text(args, "windowTitle");
            if (title.Length != 0 && title != Windows.Title(window))
                throw new InvalidOperationException("TARGET_TITLE_CHANGED: enumerate windows again");
            return window;
        }

        private static object Pattern(AutomationElement element, AutomationPattern pattern)
        {
            object value;
            return element.TryGetCurrentPattern(pattern, out value) ? value : null;
        }

        private static string ReadValue(AutomationElement element)
        {
            if (element.Current.IsPassword) return null;
            ValuePattern value = (ValuePattern)Pattern(element, ValuePattern.Pattern);
            if (value != null) return value.Current.Value;
            RangeValuePattern range = (RangeValuePattern)Pattern(element, RangeValuePattern.Pattern);
            return range == null ? null : range.Current.Value.ToString(CultureInfo.InvariantCulture);
        }

        private static string Limit(string text, int length)
        {
            return text == null || text.Length <= length ? text : text.Substring(0, length);
        }

        private static Observation Describe(AutomationElement element, IntPtr window)
        {
            AutomationElement.AutomationElementInformation properties = element.Current;
            string id = window.ToInt64().ToString("X", CultureInfo.InvariantCulture) + ":" +
                        string.Join(".", element.GetRuntimeId());
            Index[id] = new Observed { Window = window, Process = Windows.ProcessId(window), Element = element };
            Rectangle bounds = ElementBounds(element);
            Observation item = new Observation { Id = id };
            item.Properties = Object("id", id, "name", Limit(properties.Name, 1024), "value", Limit(ReadValue(element), 1024),
                                     "role", properties.ControlType.ProgrammaticName.Replace("ControlType.", ""),
                                     "automationId", properties.AutomationId, "enabled", properties.IsEnabled,
                                     "offscreen", properties.IsOffscreen, "boundingBox", RectangleData(bounds),
                                     "children", item.Children);
            return item;
        }

        private static Map Tree(IntPtr window, Map args, List<Map> flat)
        {
            int depth = Math.Max(0, Math.Min(28, Number(args, "maxDepth", 9)));
            int budget = Math.Max(1, Math.Min(1800, Number(args, "maxNodes", 400)));
            if (Index.Count >= 6000) Index.Clear();
            return Walk(AutomationElement.FromHandle(window), window, depth, ref budget, flat);
        }

        private static Map Walk(AutomationElement element, IntPtr window, int depth, ref int budget, List<Map> flat)
        {
            budget--;
            Observation node;
            try { node = Describe(element, window); }
            catch (ElementNotAvailableException) { return null; }
            flat.Add(node.Properties);
            if (depth <= 0 || budget <= 0) return node.Properties;
            AutomationElement child = ControlTree.GetFirstChild(element);
            while (child != null && budget > 0)
            {
                Map data = Walk(child, window, depth - 1, ref budget, flat);
                if (data != null) node.Children.Add(data);
                if (budget > 0) child = ControlTree.GetNextSibling(child);
            }
            return node.Properties;
        }

        private static AutomationElement Element(IntPtr window, Map args)
        {
            string id = Text(args, "elementId");
            Observed observation;
            if (!Index.TryGetValue(id, out observation) || observation.Window != window ||
                observation.Process != Windows.ProcessId(window))
                throw new InvalidOperationException("ELEMENT_NOT_OBSERVED: inspect the selected window first");
            AutomationElement root = AutomationElement.FromHandle(window);
            AutomationElement item = observation.Element;
            for (int depth = 0; item != null && depth < 96; depth++)
            {
                if (Automation.Compare(item, root)) return observation.Element;
                item = TreeWalker.RawViewWalker.GetParent(item);
            }
            Index.Remove(id);
            throw new InvalidOperationException("ELEMENT_MOVED: inspect the selected window again");
        }

        private static IEnumerable<Map> Search(List<Map> controls, string query)
        {
            return controls.Where(node => new[] { node["name"], node["value"], node["automationId"] }.Any(
                value => value != null && ((string)value).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0));
        }

        private static Map Screenshot(IntPtr window, Map args, bool remember = true)
        {
            if (remember) lastCapture = null;
            if (Windows.IsIconic(window)) throw new InvalidOperationException("WINDOW_MINIMIZED");
            Rectangle bounds = Windows.Bounds(window);
            uint processId = Windows.ProcessId(window);
            if (bounds.Width <= 0 || bounds.Height <= 0 || (long)bounds.Width * bounds.Height > 25000000)
                throw new InvalidOperationException("UNSUPPORTED_CAPTURE_SIZE");

            using (Bitmap bitmap = Windows.CaptureWindow(window))
            {
                if (Windows.Bounds(window) != bounds || Windows.ProcessId(window) != processId)
                    throw new InvalidOperationException("SCREENSHOT_CHANGED: the window changed while it was being captured");
                int max = Math.Max(240, Math.Min(3600, Number(args, "maxWidth", 1600)));
                double scale = Math.Min(1, max / (double)Math.Max(bounds.Width, bounds.Height));
                Size size = new Size(Math.Max(1, (int)Math.Round(bounds.Width * scale)),
                                     Math.Max(1, (int)Math.Round(bounds.Height * scale)));
                using (Bitmap resized = bitmap.Size == size ? null : new Bitmap(bitmap, size))
                using (MemoryStream data = new MemoryStream())
                {
                    (resized ?? bitmap).Save(data, ImageFormat.Png);
                    Map result = Object("bounds", RectangleData(bounds), "imageScale", scale,
                                        "width", size.Width, "height", size.Height, "mimeType", "image/png",
                                        "base64", Convert.ToBase64String(data.ToArray()));
                    if (remember)
                    {
                        string id = Guid.NewGuid().ToString("N");
                        lastCapture = new Capture { Id = id, Window = window, ProcessId = processId,
                                                    Bounds = bounds, Pixels = size };
                        result["screenshotId"] = id;
                    }
                    return result;
                }
            }
        }

        private static bool Invoke(AutomationElement element)
        {
            if (!element.Current.IsEnabled) throw new InvalidOperationException("ELEMENT_DISABLED");
            InvokePattern invoke = (InvokePattern)Pattern(element, InvokePattern.Pattern);
            if (invoke != null) { invoke.Invoke(); return true; }
            SelectionItemPattern select = (SelectionItemPattern)Pattern(element, SelectionItemPattern.Pattern);
            if (select != null) { select.Select(); return true; }
            TogglePattern toggle = (TogglePattern)Pattern(element, TogglePattern.Pattern);
            if (toggle != null) { toggle.Toggle(); return true; }
            ExpandCollapsePattern expand = (ExpandCollapsePattern)Pattern(element, ExpandCollapsePattern.Pattern);
            if (expand != null)
            {
                if (expand.Current.ExpandCollapseState == ExpandCollapseState.Expanded) expand.Collapse();
                else expand.Expand();
                return true;
            }
            return false;
        }

        private static Map SetValue(AutomationElement element, string next)
        {
            if (element.Current.IsPassword) throw new InvalidOperationException("PASSWORD_CONTROL");
            ValuePattern value = (ValuePattern)Pattern(element, ValuePattern.Pattern);
            if (value != null && !value.Current.IsReadOnly) value.SetValue(next);
            else
            {
                RangeValuePattern range = (RangeValuePattern)Pattern(element, RangeValuePattern.Pattern);
                double numeric;
                if (range == null || range.Current.IsReadOnly ||
                    !double.TryParse(next, NumberStyles.Float, CultureInfo.InvariantCulture, out numeric))
                    throw new InvalidOperationException("ELEMENT_VALUE_NOT_WRITABLE");
                range.SetValue(numeric);
            }
            return Object("ok", true, "method", "uia", "verifyValue", ReadValue(element));
        }

        private static Point PointFor(IntPtr window, Map args)
        {
            Map image = Field(args, "imagePoint") as Map;
            if (image != null)
            {
                Capture capture = lastCapture;
                if (capture == null || capture.Id != Text(image, "screenshotId"))
                    throw new InvalidOperationException("SCREENSHOT_CHANGED: use the latest screenshot");
                if (capture.Window != window || capture.ProcessId != Windows.ProcessId(window))
                    throw new InvalidOperationException("SCREENSHOT_TARGET_MISMATCH");
                if (capture.Bounds != Windows.Bounds(window))
                    throw new InvalidOperationException("SCREENSHOT_CHANGED: re-observe the moved or resized window");

                int x = Number(image, "x");
                int y = Number(image, "y");
                if (x < 0 || y < 0 || x >= capture.Pixels.Width || y >= capture.Pixels.Height)
                    throw new ArgumentException("IMAGE_POINT_OUT_OF_BOUNDS");
                return new Point(capture.Bounds.Left + (int)Math.Round(x * (double)capture.Bounds.Width / capture.Pixels.Width),
                                 capture.Bounds.Top + (int)Math.Round(y * (double)capture.Bounds.Height / capture.Pixels.Height));
            }
            if (Field(args, "x") != null && Field(args, "y") != null) return new Point(Number(args, "x"), Number(args, "y"));
            Rectangle bounds = ElementBounds(Element(window, args));
            if (bounds.Width <= 0 || bounds.Height <= 0) throw new InvalidOperationException("ELEMENT_NOT_VISIBLE");
            return new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
        }

        private static ushort VirtualKey(string text)
        {
            switch (text.ToLowerInvariant())
            {
                case "ctrl": case "control": return 0x11;
                case "alt": case "option": return 0x12;
                case "shift": return 0x10;
                case "return": case "enter": return 13;
                case "esc": case "escape": return 27;
                case "backspace": return 8;
                case "space": return 32;
                case "pageup": return 0x21;
                case "pagedown": return 0x22;
            }
            if (text.Length == 1)
            {
                char letter = char.ToUpperInvariant(text[0]);
                if ((letter >= 'A' && letter <= 'Z') || (letter >= '0' && letter <= '9')) return letter;
            }
            Keys key;
            if (Enum.TryParse(text, true, out key) &&
                ((key >= Keys.F1 && key <= Keys.F12) || (key >= Keys.End && key <= Keys.Down) ||
                 key == Keys.Tab || key == Keys.Delete || key == Keys.Insert)) return (ushort)key;
            throw new ArgumentException("UNSUPPORTED_KEY: " + text);
        }

        private static Map Launch(Map args)
        {
            string app = Text(args, "target").Trim();
            if (app.Length == 0 || app.IndexOfAny(new [] { '\r', '\n', '\0' }) >= 0)
                throw new ArgumentException("INVALID_APPLICATION_TARGET");
            ProcessStartInfo start = new ProcessStartInfo(app) { UseShellExecute = true };
            using (Process process = Process.Start(start))
                return Object("ok", true, "verification", "sent", "processId", process == null ? (object)null : process.Id);
        }

        private static Map Observe(string action, IntPtr window, Map args)
        {
            if (action == "screenshot" || action == "ocr")
                return Object("ok", true, "window", WindowData(window), "screenshot",
                              Screenshot(window, args, action == "screenshot" || Flag(args, "includeScreenshot")));
            List<Map> flat = new List<Map>();
            Stopwatch wait = Stopwatch.StartNew();
            int limit = Math.Max(0, Math.Min(30000, Number(args, "timeoutMs", 5000)));
            do
            {
                Map tree = Tree(window, args, flat);
                if (action == "snapshot")
                {
                    return Object("ok", true, "window", WindowData(window), "tree", tree, "screenshot",
                                  Flag(args, "includeScreenshot", true) ? Screenshot(window, args) : null);
                }
                if (action == "accessibility_tree")
                    return Object("ok", true, "window", WindowData(window), "tree", tree);
                Map[] matches = Search(flat, Text(args, "query")).Take(40).ToArray();
                if (action == "find" || matches.Length != 0)
                    return Object("ok", true, "matched", matches);
                Thread.Sleep(150);
                flat.Clear();
            } while (wait.ElapsedMilliseconds < limit);
            return Object("ok", true, "matched", new Map[0], "timedOut", true);
        }

        private static Map Input(string action, IntPtr window, Map args, string product)
        {
            bool ownBanner = !Takeover.IsOpen;
            if (ownBanner) Takeover.Begin(product, window);
            try
            {
                Takeover.Check();
                if (Flag(args, "activate", true)) Windows.Activate(window);
                switch (action)
                {
                    case "activate_window": Windows.Activate(window); break;
                    case "focus": Element(window, args).SetFocus(); break;
                    case "click": case "double_click":
                        Point click = PointFor(window, args);
                        Windows.Click(window, click, Text(args, "button", "left"), action == "double_click");
                        Takeover.Check();
                        return Object("ok", true, "verification", "sent", "x", click.X, "y", click.Y);
                    case "move": Windows.Move(window, PointFor(window, args)); break;
                    case "drag":
                        var path = (System.Collections.IList)Field(args, "path");
                        List<Point> points = new List<Point>();
                        foreach (Map stop in path) points.Add(new Point(Number(stop, "x"), Number(stop, "y")));
                        Windows.Drag(window, points, Text(args, "button", "left"));
                        break;
                    case "scroll":
                        Rectangle box = Windows.Bounds(window);
                        Point point = Field(args, "elementId") != null || Field(args, "x") != null
                            ? PointFor(window, args) : new Point(box.Left + box.Width / 2, box.Top + box.Height / 2);
                        string direction = Text(args, "direction", "down");
                        int ticks = Math.Max(1, Math.Min(25, Number(args, "amount", 3)));
                        int vertical = Number(args, "deltaY");
                        int horizontal = Number(args, "deltaX");
                        if (Field(args, "deltaY") != null || Field(args, "deltaX") != null)
                        {
                            if (vertical != 0) Windows.Wheel(window, point, -vertical, false);
                            if (horizontal != 0) Windows.Wheel(window, point, horizontal, true);
                        }
                        else
                        {
                            int movement = 120 * ticks * ((direction == "down" || direction == "left") ? -1 : 1);
                            Windows.Wheel(window, point, movement, direction == "left" || direction == "right");
                        }
                        break;
                    case "keypress":
                        object[] values = Field(args, "keys") as object[];
                        if (values == null) throw new ArgumentException("KEYS_REQUIRED");
                        List<ushort> keys = values.Select(key => VirtualKey((string)key)).Distinct().ToList();
                        if (keys.Count(key => key != 0x10 && key != 0x11 && key != 0x12) != 1)
                            throw new ArgumentException("EXPECT_ONE_NON_MODIFIER");
                        Windows.Shortcut(window, keys.OrderBy(key => key == 0x10 || key == 0x11 || key == 0x12 ? 0 : 1).ToList());
                        break;
                    case "type_text":
                        Windows.UnicodeText(window, Text(args, "text"));
                        break;
                    default: throw new ArgumentException("UNKNOWN_ACTION: " + action);
                }
                Takeover.Check();
                return Object("ok", true, "verification", "sent");
            }
            finally { if (ownBanner) Takeover.End(); }
        }

        private static Map Dispatch(string action, Map args, string product)
        {
            if (action == "health") return Health();
            if (action == "list_windows") return ListWindows(args);
            if (action == "launch_app") return Launch(args);
            if (action == "end") { Takeover.End(); return Object("ok", true); }
            Takeover.Check();
            if (action == "wait")
            {
                Stopwatch timer = Stopwatch.StartNew();
                int duration = Math.Max(0, Math.Min(30000, Number(args, "milliseconds", 250)));
                while (timer.ElapsedMilliseconds < duration)
                {
                    Thread.Sleep(Math.Min(50, duration - (int)timer.ElapsedMilliseconds > 0
                        ? duration - (int)timer.ElapsedMilliseconds : 1));
                    Takeover.Check();
                }
                return Object("ok", true);
            }
            IntPtr window = Target(args);
            switch (action)
            {
                case "begin": Takeover.Begin(product, window); return Object("ok", true);
                case "snapshot": case "accessibility_tree": case "screenshot": case "ocr": case "find": case "wait_for":
                    return Observe(action, window, args);
                case "element_info": return Object("ok", true, "element", Describe(Element(window, args), window).Properties);
                case "set_value": return SetValue(Element(window, args), Text(args, "value"));
                case "invoke":
                    if (!Invoke(Element(window, args))) throw new InvalidOperationException("ELEMENT_CANNOT_BE_INVOKED");
                    return Object("ok", true, "method", "uia", "verification", "sent");
                case "close_window":
                    if (!Windows.PostMessage(window, WM_CLOSE, IntPtr.Zero, IntPtr.Zero))
                        throw new InvalidOperationException("CLOSE_REQUEST_FAILED");
                    return Object("ok", true, "verification", "sent");
                case "move_window":
                    Rectangle current = Windows.Bounds(window);
                    if (!Windows.SetWindowPos(window, IntPtr.Zero, Number(args, "x", current.X), Number(args, "y", current.Y),
                                              Number(args, "width", current.Width), Number(args, "height", current.Height), 0x14))
                        throw new InvalidOperationException("MOVE_WINDOW_FAILED");
                    return Object("ok", true, "bounds", RectangleData(Windows.Bounds(window)));
                case "click":
                    if (Text(args, "button", "left") == "left" && Text(args, "dispatch", "auto") != "foreground" &&
                        Field(args, "elementId") != null && Invoke(Element(window, args)))
                        return Object("ok", true, "method", "uia", "verification", "sent");
                    return Input(action, window, args, product);
                default: return Input(action, window, args, product);
            }
        }

        public static string Execute(string action, string arguments, string product)
        {
            Windows.UsePhysicalCoordinates();
            try
            {
                Map args = Json.Deserialize<Map>(arguments);
                return Json.Serialize(Dispatch(action, args, product));
            }
            catch (Exception error) { return Json.Serialize(Object("ok", false, "error", error.Message)); }
        }

        public static void Close() { Takeover.End(); }
    }
}
