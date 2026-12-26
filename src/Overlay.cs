using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;

namespace PulseApp
{
    /// <summary>Windows calls shared by the crosshair program and by Pulse, which talks to it.</summary>
    static class Win
    {
        public const uint CopyData = 0x4A, Toggle = 0x8001, Ask = 0x8002, Quit = 0x8003;
        public const int IsVisible = 1, HotKeyOk = 2, Alive = 4;

        [StructLayout(LayoutKind.Sequential)] public struct Area { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] public struct CopyDataStruct { public IntPtr Tag; public int Bytes; public IntPtr Data; }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll")] public static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint ms, out IntPtr result);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out Area r);
        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    }

    /// <summary>
    /// The crosshair as its own small program ("Pulse.exe --crosshair"), so it can outlive the Pulse window.
    /// One see-through window in the middle of the screen, drawn once by Windows. No timer, no WPF. Clicks pass
    /// through, and it does not read from, inject into or hook the game. Ctrl+Alt+X is the only key it learns about.
    /// </summary>
    static class CrossProgram
    {
        public const string ClassName = "PulseCrosshair";
        const int KeyId = 1;

        delegate IntPtr Proc(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WndClass { public uint Style; public Proc Proc; public int A, B; public IntPtr Instance, Icon, Cursor, Brush; public string Menu, Name; }
        [StructLayout(LayoutKind.Sequential)] struct Msg { public IntPtr H; public uint Id; public IntPtr W, L; public uint Time; public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] struct MonitorInfo { public int Size; public Win.Area Screen, Work; public uint Flags; }
        [StructLayout(LayoutKind.Sequential)] struct Pt { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] struct Blend { public byte Op, Flags, Alpha, Format; }
        [StructLayout(LayoutKind.Sequential)] struct BitmapInfo { public int Size, Width, Height; public short Planes, Bits; public int Compression, Image, Xp, Yp, Used, Important; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern ushort RegisterClass(ref WndClass c);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateWindowEx(int ex, string cls, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr p);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr DefWindowProc(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern int GetMessage(out Msg m, IntPtr h, uint min, uint max);
        [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref Msg m);
        [DllImport("user32.dll")] static extern void PostQuitMessage(int code);
        [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int how);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int height, uint flags);
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint key);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
        [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr m, ref MonitorInfo i);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, ref Pt pos, ref Pt size, IntPtr src, ref Pt from, int key, ref Blend b, int flags);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo i, uint use, out IntPtr bits, IntPtr section, uint offset);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);

        static readonly Proc proc = Handle; // Windows keeps calling this, so it must not be collected
        static CrossSettings settings;
        static Win.Area screen;
        static bool visible, keyOk, fixedScreen;

        /// <param name="testScreen">"left,top,right,bottom" for tests outside the visible area; null in real use.</param>
        public static int Run(string packed, bool show, string testScreen)
        {
            string cls = testScreen == null ? ClassName : ClassName + testScreen;
            bool first;
            using (new Mutex(true, "Pulse." + cls, out first))
            {
                if (!first) return 0;
                settings = CrossSettings.Unpack(packed);
                if (testScreen != null)
                {
                    int[] v = Array.ConvertAll(testScreen.Split(','), int.Parse);
                    screen = new Win.Area { Left = v[0], Top = v[1], Right = v[2], Bottom = v[3] };
                    fixedScreen = true;
                }
                var c = new WndClass { Proc = proc, Name = cls };
                if (RegisterClass(ref c) == 0) return 1;
                // Layered, click-through, always on top, not in Alt+Tab, never takes the focus.
                IntPtr h = CreateWindowEx(0x80000 | 0x20 | 0x8 | 0x80 | 0x08000000, cls, "Pulse Crosshair", 0x80000000, 0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                if (h == IntPtr.Zero) return 1;
                if (!fixedScreen) keyOk = RegisterHotKey(h, KeyId, 0x4000 | 0x2 | 0x1, 0x58);
                if (show) Toggle(h);
                Msg m;
                while (GetMessage(out m, IntPtr.Zero, 0, 0) > 0) DispatchMessage(ref m);
            }
            return 0;
        }

        static IntPtr Handle(IntPtr h, uint msg, IntPtr w, IntPtr l)
        {
            try
            {
                switch (msg)
                {
                    case 0x312: Toggle(h); return IntPtr.Zero; // hotkey
                    case Win.Toggle: Toggle(h); return State();
                    case Win.Ask: return State();
                    case Win.Quit: DestroyWindow(h); return IntPtr.Zero;
                    case Win.CopyData:
                        var d = (Win.CopyDataStruct)Marshal.PtrToStructure(l, typeof(Win.CopyDataStruct));
                        settings = CrossSettings.Unpack(Marshal.PtrToStringUni(d.Data, d.Bytes / 2));
                        if (visible) Draw(h);
                        return State();
                    case 0x7E: // the resolution changed, for example because a game started
                        if (visible) { FindScreen(h); Draw(h); }
                        break;
                    case 0x2: UnregisterHotKey(h, KeyId); PostQuitMessage(0); return IntPtr.Zero;
                }
            }
            catch (FormatException) { return IntPtr.Zero; } // unreadable settings: keep the current look
            return DefWindowProc(h, msg, w, l);
        }

        static IntPtr State() { return new IntPtr(Win.Alive | (visible ? Win.IsVisible : 0) | (keyOk ? Win.HotKeyOk : 0)); }

        static void Toggle(IntPtr h)
        {
            visible = !visible;
            if (!visible) { ShowWindow(h, 0); return; }
            FindScreen(GetForegroundWindow()); // the screen you are playing on
            Draw(h);
            ShowWindow(h, 8); // show without taking the focus
            SetWindowPos(h, new IntPtr(-1), 0, 0, 0, 0, 0x13);
        }

        static void FindScreen(IntPtr near)
        {
            if (fixedScreen) return;
            var i = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
            if (GetMonitorInfo(MonitorFromWindow(near, 1), ref i)) screen = i.Screen;
        }

        static void Draw(IntPtr h)
        {
            int n = settings.Box;
            var pos = new Pt { X = screen.Left + (screen.Right - screen.Left) / 2 - n / 2, Y = screen.Top + (screen.Bottom - screen.Top) / 2 - n / 2 };
            var size = new Pt { X = n, Y = n };
            var zero = new Pt();
            var info = new BitmapInfo { Size = 40, Width = n, Height = -n, Planes = 1, Bits = 32 };
            var blend = new Blend { Alpha = 255, Format = 1 };
            IntPtr dc = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(dc), bits;
            IntPtr bmp = CreateDIBSection(dc, ref info, 0, out bits, IntPtr.Zero, 0);
            try
            {
                if (bmp == IntPtr.Zero) return;
                Marshal.Copy(settings.Pixels(), 0, bits, n * n);
                IntPtr old = SelectObject(mem, bmp);
                UpdateLayeredWindow(h, dc, ref pos, ref size, mem, ref zero, 0, ref blend, 2);
                SelectObject(mem, old);
            }
            finally { if (bmp != IntPtr.Zero) DeleteObject(bmp); DeleteDC(mem); ReleaseDC(IntPtr.Zero, dc); }
        }
    }

    /// <summary>Pulse's side: starts the crosshair program and sends it orders.</summary>
    class CrossClient
    {
        readonly string testScreen, cls;
        public CrossClient(string testScreen)
        {
            this.testScreen = testScreen;
            cls = testScreen == null ? CrossProgram.ClassName : CrossProgram.ClassName + testScreen;
        }

        public IntPtr Window { get { return Win.FindWindow(cls, null); } }

        int Send(uint msg)
        {
            IntPtr h = Window, r;
            if (h == IntPtr.Zero || Win.SendMessageTimeout(h, msg, IntPtr.Zero, IntPtr.Zero, 2, 500, out r) == IntPtr.Zero) return 0;
            return r.ToInt32();
        }

        /// <summary>0 if it is not running, otherwise a mix of Alive, IsVisible and HotKeyOk.</summary>
        public int State() { return Send(Win.Ask); }
        public void Quit() { Send(Win.Quit); }

        public void Start(CrossSettings s, bool show)
        {
            string args = "--crosshair \"" + s.Pack() + "\" " + (show ? "show" : "hide") + (testScreen == null ? "" : " " + testScreen);
            using (Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, args) { UseShellExecute = false })) { }
        }

        public void Toggle(CrossSettings s)
        {
            if (State() == 0) Start(s, true); else Send(Win.Toggle);
        }

        public void Update(CrossSettings s)
        {
            IntPtr h = Window, r;
            if (h == IntPtr.Zero) return;
            string text = s.Pack();
            IntPtr data = Marshal.StringToHGlobalUni(text), box = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(Win.CopyDataStruct)));
            try
            {
                Marshal.StructureToPtr(new Win.CopyDataStruct { Bytes = text.Length * 2, Data = data }, box, false);
                Win.SendMessageTimeout(h, Win.CopyData, IntPtr.Zero, box, 2, 500, out r);
            }
            finally { Marshal.FreeHGlobal(data); Marshal.FreeHGlobal(box); }
        }

        /// <summary>For the test: size, position and flags of the real window.</summary>
        public string Describe()
        {
            Win.Area r;
            IntPtr h = Window;
            Win.GetWindowRect(h, out r);
            int f = Win.GetWindowLong(h, -20);
            return r.Left + "," + r.Top + " " + (r.Right - r.Left) + "x" + (r.Bottom - r.Top) + ((f & 0x20) != 0 ? " klickdurchlässig" : "") + ((f & 0x08000000) != 0 ? " ohne-Fokus" : "") + ((f & 8) != 0 ? " vorn" : "");
        }
    }
}
