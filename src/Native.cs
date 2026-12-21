using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace TaskbarStudio
{
    static class Native
    {
        // ---------- Composição da barra (efeitos ao vivo) ----------
        [StructLayout(LayoutKind.Sequential)]
        struct AccentPolicy { public int AccentState; public int AccentFlags; public uint GradientColor; public int AnimationId; }

        [StructLayout(LayoutKind.Sequential)]
        struct WindowCompositionAttributeData { public int Attribute; public IntPtr Data; public int SizeOfData; }

        [DllImport("user32.dll")]
        static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr FindWindow(string cls, string name);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string name);

        const int WCA_ACCENT_POLICY = 19;

        public static void SetAccent(IntPtr hwnd, int state, uint color)
        {
            AccentPolicy ap = new AccentPolicy();
            ap.AccentState = state;
            ap.AccentFlags = 2;
            ap.GradientColor = color;
            int size = Marshal.SizeOf(ap);
            IntPtr p = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(ap, p, false);
                WindowCompositionAttributeData d = new WindowCompositionAttributeData();
                d.Attribute = WCA_ACCENT_POLICY;
                d.Data = p;
                d.SizeOfData = size;
                SetWindowCompositionAttribute(hwnd, ref d);
            }
            finally { Marshal.FreeHGlobal(p); }
        }

        /// <summary>Barra principal + barras dos outros monitores.</summary>
        public static List<IntPtr> GetTaskbars()
        {
            List<IntPtr> list = new List<IntPtr>();
            IntPtr main = FindWindow("Shell_TrayWnd", null);
            if (main != IntPtr.Zero) list.Add(main);
            IntPtr h = IntPtr.Zero;
            while ((h = FindWindowEx(IntPtr.Zero, h, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
                list.Add(h);
            return list;
        }

        // ---------- Ocultar automaticamente ----------
        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        struct APPBARDATA { public int cbSize; public IntPtr hWnd; public uint uCallbackMessage; public uint uEdge; public RECT rc; public IntPtr lParam; }

        [DllImport("shell32.dll")]
        static extern IntPtr SHAppBarMessage(uint msg, ref APPBARDATA data);

        const uint ABM_GETSTATE = 4, ABM_SETSTATE = 10;
        const int ABS_AUTOHIDE = 1, ABS_ALWAYSONTOP = 2;

        static int GetAppBarState()
        {
            APPBARDATA d = new APPBARDATA();
            d.cbSize = Marshal.SizeOf(d);
            return (int)SHAppBarMessage(ABM_GETSTATE, ref d);
        }

        public static bool GetAutoHide() { return (GetAppBarState() & ABS_AUTOHIDE) != 0; }

        public static void SetAutoHide(bool on)
        {
            int cur = GetAppBarState();
            int next = on ? (cur | ABS_AUTOHIDE) : ((cur & ~ABS_AUTOHIDE) | ABS_ALWAYSONTOP);
            APPBARDATA d = new APPBARDATA();
            d.cbSize = Marshal.SizeOf(d);
            d.hWnd = FindWindow("Shell_TrayWnd", null);
            d.lParam = (IntPtr)next;
            SHAppBarMessage(ABM_SETSTATE, ref d);
        }

        // ---------- Avisar o Windows sobre mudanças ----------
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, string lParam, uint flags, uint timeout, out IntPtr result);

        public static void BroadcastSettingChange(string area)
        {
            IntPtr r;
            SendMessageTimeout((IntPtr)0xFFFF, 0x001A, IntPtr.Zero, area, 0x0002, 300, out r);
        }

        // ---------- Detectar janelas maximizadas ----------
        delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr hwnd);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        public static IntPtr MonitorOf(IntPtr hwnd) { return MonitorFromWindow(hwnd, 2 /*NEAREST*/); }

        public static HashSet<IntPtr> MonitorsWithMaximizedWindow()
        {
            HashSet<IntPtr> set = new HashSet<IntPtr>();
            EnumWindows((h, l) =>
            {
                if (!IsWindowVisible(h) || !IsZoomed(h)) return true;
                int cloaked;
                if (DwmGetWindowAttribute(h, 14 /*DWMWA_CLOAKED*/, out cloaked, 4) == 0 && cloaked != 0) return true;
                int ex = GetWindowLong(h, -20 /*GWL_EXSTYLE*/);
                if ((ex & 0x80 /*WS_EX_TOOLWINDOW*/) != 0) return true;
                set.Add(MonitorOf(h));
                return true;
            }, IntPtr.Zero);
            return set;
        }

        // ---------- Modo dock ----------
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
        [DllImport("user32.dll")] public static extern int SetWindowRgn(IntPtr hwnd, IntPtr rgn, bool redraw);
        [DllImport("user32.dll")] static extern int GetWindowRgn(IntPtr hwnd, IntPtr rgn);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateRoundRectRgn(int l, int t, int r, int b, int w, int h);
        [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
        [DllImport("gdi32.dll")] public static extern int CombineRgn(IntPtr dest, IntPtr a, IntPtr b, int mode);
        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr obj);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr h, int cmd);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hwnd, int index, int value);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder sb, int max);
        [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO mi);

        [StructLayout(LayoutKind.Sequential)]
        struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public int dwFlags; }

        public static bool GetRect(IntPtr h, out DockEngine.NRect r)
        {
            RECT w;
            if (!GetWindowRect(h, out w)) { r = new DockEngine.NRect(); return false; }
            r = new DockEngine.NRect(w.Left, w.Top, w.Right - w.Left, w.Bottom - w.Top);
            return true;
        }

        public static bool HasRegion(IntPtr h)
        {
            IntPtr tmp = CreateRectRgn(0, 0, 0, 0);
            try { return GetWindowRgn(h, tmp) > 1; /* SIMPLEREGION ou COMPLEXREGION */ }
            finally { DeleteObject(tmp); }
        }

        public static bool IsVisible(IntPtr h) { return IsWindowVisible(h); }

        public static bool GetMonitorRect(IntPtr hwnd, out DockEngine.NRect r)
        {
            MONITORINFO mi = new MONITORINFO();
            mi.cbSize = Marshal.SizeOf(mi);
            if (!GetMonitorInfo(MonitorOf(hwnd), ref mi)) { r = new DockEngine.NRect(); return false; }
            r = new DockEngine.NRect(mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right - mi.rcMonitor.Left, mi.rcMonitor.Bottom - mi.rcMonitor.Top);
            return true;
        }

        public static IntPtr PrevWindow(IntPtr h) { return GetWindow(h, 3 /*GW_HWNDPREV*/); }

        /// <summary>Coloca a janela logo abaixo de outra (sem esperar resposta, para não travar).</summary>
        public static void PlaceBelow(IntPtr h, IntPtr above, DockEngine.NRect r)
        {
            SetWindowPos(h, above, r.X, r.Y, r.W, r.H, 0x0010 /*NOACTIVATE*/ | 0x4000 /*ASYNCWINDOWPOS*/);
        }

        /// <summary>Versão direta (só para janelas da própria thread).</summary>
        public static void PlaceBelowNow(IntPtr h, IntPtr above, DockEngine.NRect r)
        {
            SetWindowPos(h, above, r.X, r.Y, r.W, r.H, 0x0010 /*NOACTIVATE*/);
        }

        public delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
        [DllImport("user32.dll")] public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
        [DllImport("user32.dll")] public static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        public static uint ProcessOf(IntPtr h) { uint pid; GetWindowThreadProcessId(h, out pid); return pid; }

        public static void ShowNoActivate(IntPtr h, bool show) { ShowWindowAsync(h, show ? 4 /*SW_SHOWNOACTIVATE*/ : 0); }

        /// <summary>Janela que não recebe cliques, não ativa e não aparece no Alt+Tab.</summary>
        public static void MakeOverlay(IntPtr h)
        {
            int ex = GetWindowLong(h, -20);
            SetWindowLong(h, -20, ex | 0x20 /*TRANSPARENT*/ | 0x80 /*TOOLWINDOW*/ | 0x08000000 /*NOACTIVATE*/);
        }

        /// <summary>Monitores com um app em tela cheia na frente (vídeo, jogo, apresentação).</summary>
        public static HashSet<IntPtr> MonitorsWithFullscreenWindow()
        {
            HashSet<IntPtr> set = new HashSet<IntPtr>();
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero || IsZoomed(fg)) return set;
            System.Text.StringBuilder sb = new System.Text.StringBuilder(64);
            GetClassName(fg, sb, 64);
            string cls = sb.ToString();
            if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd") return set;
            RECT w;
            if (!GetWindowRect(fg, out w)) return set;
            IntPtr mon = MonitorOf(fg);
            MONITORINFO mi = new MONITORINFO();
            mi.cbSize = Marshal.SizeOf(mi);
            if (!GetMonitorInfo(mon, ref mi)) return set;
            if (w.Left <= mi.rcMonitor.Left && w.Top <= mi.rcMonitor.Top && w.Right >= mi.rcMonitor.Right && w.Bottom >= mi.rcMonitor.Bottom)
                set.Add(mon);
            return set;
        }

        // ---------- Barra de título escura da janela do app ----------
        public static void UseDarkTitleBar(IntPtr hwnd, int captionColorRef)
        {
            int one = 1;
            DwmSetWindowAttribute(hwnd, 20 /*DWMWA_USE_IMMERSIVE_DARK_MODE*/, ref one, 4);
            DwmSetWindowAttribute(hwnd, 35 /*DWMWA_CAPTION_COLOR*/, ref captionColorRef, 4);
        }
    }
}
