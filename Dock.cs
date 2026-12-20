global using System;
global using System.IO;
global using System.Linq;
global using System.Threading;
global using System.Threading.Tasks;
global using System.Collections.Generic;
global using System.Windows;
global using System.Windows.Controls;
global using System.Windows.Media;
global using System.Windows.Interop;
global using System.Diagnostics;
global using Microsoft.Win32;
global using Forms = System.Windows.Forms;
using System.Runtime.InteropServices;
using System.Windows.Automation;

static class Dock
{
    [StructLayout(LayoutKind.Sequential)]
    struct Box { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    struct AppBar { public int Size; public nint Window; public uint Message, Edge; public Box Bounds; public nint Param; }

    [DllImport("shell32.dll")] static extern nuint SHAppBarMessage(uint msg, ref AppBar data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint FindWindow(string name, string? title);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint hwnd, out Box rect);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("user32.dll")] static extern nint GetTopWindow(nint parent);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint hwnd, uint attribute, out int value, int size);
    [DllImport("user32.dll")] static extern nint GetShellWindow();
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32.dll")] static extern int GetWindowLongW(nint hwnd, int index);
    [DllImport("user32.dll")] static extern int SetWindowLongW(nint hwnd, int index, int style);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessage(string name);
    public static readonly uint Restart = RegisterWindowMessage("TaskbarCreated");
    public static readonly uint ShellChange = RegisterWindowMessage("SHELLHOOK");
    [DllImport("user32.dll")] static extern bool RegisterShellHookWindow(nint window);
    public static nint Handle(Window w) => new WindowInteropHelper(w).EnsureHandle();
    public static double Scale(Window w) => Math.Max(96u, GetDpiForWindow(Handle(w))) / 96d;
    public static double PrimaryScale(Window fallback)
    {
        uint dpi = GetDpiForWindow(FindWindow("Shell_TrayWnd", null));
        return dpi > 0 ? dpi / 96d : Scale(fallback);
    }
    public static void Passive(Window w)
    {
        var h = Handle(w);
        RegisterShellHookWindow(h);
        SetWindowLongW(h, -20, GetWindowLongW(h, -20) | 0x08000080);
    }
    public static void Move(Window w, Rect r) =>
        SetWindowPos(Handle(w), w.Topmost ? -1 : 0, (int)r.X, (int)r.Y, (int)r.Width, (int)r.Height, 0x10);
    public static void PlaceBackdrop(nint backdrop, Window panel, Rect r)
    {
        SetWindowPos(backdrop, Handle(panel), (int)r.X, (int)r.Y, (int)r.Width, (int)r.Height, 0x10 | 0x40);
    }
    public static void HideBackdrop(nint backdrop) => ShowWindow(backdrop, 0);
    public static Rect Bounds(Window w)
    {
        GetWindowRect(Handle(w), out var b);
        return new(b.Left, b.Top, b.Right - b.Left, b.Bottom - b.Top);
    }
    public static bool Available(out nint taskbar)
    {
        taskbar = FindWindow("Shell_TrayWnd", null);
        var data = new AppBar { Size = Marshal.SizeOf<AppBar>() };
        if (!IsWindowVisible(taskbar) || (SHAppBarMessage(4, ref data) & 1) != 0) return false;
        var s = Forms.Screen.PrimaryScreen!.Bounds;
        bool CoversScreen(nint window) => GetWindowRect(window, out var b) &&
            b.Left <= s.Left && b.Top <= s.Top && b.Right >= s.Right && b.Bottom >= s.Bottom;
        var fg = GetForegroundWindow();
        if (CoversScreen(fg) && fg != GetShellWindow() && fg != FindWindow("WorkerW", null)) return false;

        // A fullscreen presenter can remain above the taskbar without taking focus.
        const uint next = 2, cloaked = 14;
        var current = GetTopWindow(0);
        for (int i = 0; current != 0 && current != taskbar && i < 64; i++, current = GetWindow(current, next))
        {
            if (!IsWindowVisible(current) || !CoversScreen(current)) continue;
            const int topmost = 8, transparent = 0x20;
            if ((GetWindowLongW(current, -20) & (topmost | transparent)) != topmost) continue;
            if (DwmGetWindowAttribute(current, cloaked, out int hidden, sizeof(int)) == 0 && hidden == 0)
                return false;
        }
        return true;
    }
    public const int MaxHeight = 40;
    public static Rect Fit(Rect bar, double apps, double tray, double scale)
    {
        var end = tray - 8 * scale;
        var width = Math.Min(222 * scale, end - apps - 12 * scale);
        if (scale <= 0 || apps <= bar.Left || tray >= bar.Right || width < 156 * scale || bar.Height < 32 * scale)
            return Rect.Empty;
        // UIA and SetWindowPos both use physical pixels. Round inward on odd heights.
        double inset = Math.Ceiling(4 * scale);
        double height = Math.Floor(Math.Min(MaxHeight * scale, bar.Height - 2 * inset));
        double top = Math.Ceiling(bar.Top + (bar.Height - height) / 2);
        return new Rect(Math.Round(end - width), top, Math.Floor(width), height);
    }
    public static Rect Read()
    {
        try
        {
            if (!Available(out var h)) return Rect.Empty;
            var root = AutomationElement.FromHandle(h);
            Rect bar = root.Current.BoundingRectangle;
            if (bar.IsEmpty || bar.Bottom != Forms.Screen.PrimaryScreen!.Bounds.Bottom) return Rect.Empty;
            double apps = bar.Left, tray = bar.Right;
            bool start = false, list = false;
            var request = new CacheRequest { TreeScope = TreeScope.Element };
            request.Add(AutomationElement.BoundingRectangleProperty);
            request.Add(AutomationElement.AutomationIdProperty);
            request.Add(AutomationElement.ClassNameProperty);
            request.Add(AutomationElement.IsOffscreenProperty);
            using (request.Activate())
            {
                var controls = root.FindAll(TreeScope.Descendants, new OrCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                    new PropertyCondition(AutomationElement.ClassNameProperty, "TrayNotifyWnd"),
                    new PropertyCondition(AutomationElement.AutomationIdProperty, "TaskbarFrameRepeater")));
                foreach (AutomationElement el in controls)
                {
                    var x = el.Cached;
                    var r = x.BoundingRectangle;
                    if (x.IsOffscreen || r.IsEmpty || !bar.IntersectsWith(r)) continue;
                    if (x.ClassName.StartsWith("SystemTray.") || x.ClassName == "TrayNotifyWnd")
                        tray = Math.Min(tray, r.Left);
                    else
                    {
                        start |= x.AutomationId == "StartButton";
                        list |= x.AutomationId == "TaskbarFrameRepeater" || x.ClassName.Contains("TaskListButton");
                        apps = Math.Max(apps, r.Right);
                    }
                }
            }
            return start && list ? Fit(bar, apps, tray, GetDpiForWindow(h) / 96d) : Rect.Empty;
        }
        catch (Exception e) { Trace.WriteLine(e); return Rect.Empty; }
    }
}
