using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace TaskbarStudio
{
    /// <summary>
    /// Modo dock (estilo macOS): recorta cada barra de tarefas para o tamanho dos ícones
    /// (SetWindowRgn) e desenha, logo abaixo dela, uma janela transparente com o fundo
    /// arredondado. A barra em si fica transparente; quem dá a cor é o fundo do dock.
    /// </summary>
    public sealed class DockEngine : IDisposable
    {
        const int TickMs = 30;
        const int LayoutEvery = 6;     // relê a posição dos ícones a cada ~180 ms
        const int Inset = 4;           // folga entre o dock e as bordas da barra
        const int Pad = 6;             // folga entre os ícones e a ponta do dock
        const int MergeGap = 10;       // grupos mais próximos que isso viram um só

        sealed class Bar
        {
            public IntPtr Hwnd;
            public NRect Rect;
            public List<NRect> Segments = new List<NRect>();   // relativos à barra
            public string RegionKey;
            public volatile IntPtr Pill;
            public bool Hidden;
            public NRect Peek;            // faixa visível quando a barra está escondida (W = 0 se não houver)
            public bool Horizontal { get { return Rect.W >= Rect.H; } }
        }

        public struct NRect
        {
            public int X, Y, W, H;
            public NRect(int x, int y, int w, int h) { X = x; Y = y; W = w; H = h; }
            public int R { get { return X + W; } }
            public int B { get { return Y + H; } }
            public override string ToString() { return X + "," + Y + "," + W + "," + H; }
        }

        readonly Dispatcher ui;
        readonly object gate = new object();
        readonly Dictionary<IntPtr, Bar> bars = new Dictionary<IntPtr, Bar>();
        readonly Dictionary<IntPtr, Window> pills = new Dictionary<IntPtr, Window>();   // só na thread da interface
        Timer timer;
        int tick;
        bool on, showTray = true;
        int radius = 14;
        Color fill, stroke;
        bool shadow;

        public DockEngine() { ui = Dispatcher.CurrentDispatcher; }

        public bool Active { get { return on; } }

        /// <summary>Chamado na thread da interface.</summary>
        public void Update(EffectSettings s, bool lightTheme)
        {
            bool want = s.DockOn;
            lock (gate)
            {
                bool layoutChanged = showTray != s.DockTray || radius != s.DockRadius;
                showTray = s.DockTray;
                radius = s.DockRadius;
                ComputeLook(s, lightTheme, out fill, out stroke, out shadow);
                if (layoutChanged) foreach (Bar b in bars.Values) b.RegionKey = null;
                if (want && !on)
                {
                    on = true;
                    tick = 0;
                    timer = new Timer(Tick, null, 0, TickMs);
                }
                else if (!want && on)
                {
                    on = false;
                    if (timer != null) { timer.Dispose(); timer = null; }
                    foreach (Bar b in bars.Values) ClearRegion(b.Hwnd);
                    bars.Clear();
                }
            }
            if (!want) CloseAllPills();
            else RedrawAllPills();
        }

        public static void ComputeLook(EffectSettings s, bool light, out Color fill, out Color stroke, out bool shadow)
        {
            byte a = (byte)Math.Round(s.Opacity * 2.55);
            shadow = true;
            switch (s.Mode)
            {
                case EffectMode.Clear:
                    fill = Colors.Transparent; stroke = Colors.Transparent; shadow = false;
                    return;
                case EffectMode.Color:
                case EffectMode.Acrylic:
                    fill = Color.FromArgb(a, s.R, s.G, s.B);
                    break;
                default:
                    fill = light ? Color.FromArgb(0xE0, 0xF3, 0xF3, 0xF5) : Color.FromArgb(0xD8, 0x1E, 0x1E, 0x22);
                    break;
            }
            double luma = (0.2126 * fill.R + 0.7152 * fill.G + 0.0722 * fill.B) / 255.0;
            stroke = luma > 0.6 && fill.A > 120 ? Color.FromArgb(0x22, 0, 0, 0) : Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF);
            if (fill.A < 40) shadow = false;
        }

        // ================================================================
        //  Thread de trabalho
        // ================================================================

        void Tick(object state)
        {
            if (!Monitor.TryEnter(gate)) return;
            try
            {
                if (!on) return;
                bool layout = tick % LayoutEvery == 0;
                bool zcheck = tick % 3 == 0;
                tick++;

                List<IntPtr> current = Native.GetTaskbars();
                foreach (IntPtr h in new List<IntPtr>(bars.Keys))
                {
                    if (!current.Contains(h))
                    {
                        Bar dead = bars[h];
                        bars.Remove(h);
                        PostClosePill(dead.Hwnd);
                    }
                }

                HashSet<IntPtr> fullscreen = layout ? Native.MonitorsWithFullscreenWindow() : null;

                foreach (IntPtr h in current)
                {
                    Bar b;
                    if (!bars.TryGetValue(h, out b))
                    {
                        b = new Bar { Hwnd = h };
                        bars[h] = b;
                        // Descarta um recorte antigo (ex.: o app foi encerrado à força); até ler os
                        // ícones, a barra fica inteira, o que mantém o "ocultar automaticamente" funcionando.
                        ClearRegion(h);
                        PostCreatePill(b);
                    }

                    NRect r;
                    if (!Native.GetRect(h, out r)) continue;
                    bool moved = r.X != b.Rect.X || r.Y != b.Rect.Y || r.W != b.Rect.W || r.H != b.Rect.H;
                    b.Rect = r;

                    if (layout || b.Segments.Count == 0)
                    {
                        List<NRect> seg = ReadSegments(b);
                        if (seg != null && seg.Count > 0 && !SameList(seg, b.Segments))
                        {
                            b.Segments = seg;
                            PostDraw(b);
                        }
                    }

                    // Barra escondida (ocultar automaticamente): sobra uma faixa fina na borda da tela.
                    // Ela precisa continuar na região, senão o mouse não consegue mais revelar a barra.
                    b.Peek = new NRect();
                    NRect mon;
                    if (Native.GetMonitorRect(h, out mon))
                    {
                        int ix = Math.Max(r.X, mon.X), iy = Math.Max(r.Y, mon.Y);
                        int ir = Math.Min(r.R, mon.R), ib = Math.Min(r.B, mon.B);
                        if (ir > ix && ib > iy && (ir - ix < r.W || ib - iy < r.H))
                            b.Peek = new NRect(ix - r.X, iy - r.Y, ir - ix, ib - iy);
                    }

                    if (b.Segments.Count > 0)
                    {
                        string key = r.W + "x" + r.H + "|" + radius + "|" + b.Peek + "|" + string.Join(";", b.Segments);
                        if (key != b.RegionKey || (zcheck && !Native.HasRegion(h)))
                        {
                            SetRegion(b);
                            b.RegionKey = key;
                        }
                    }

                    IntPtr pill = b.Pill;
                    if (pill == IntPtr.Zero) continue;

                    if (fullscreen != null)
                    {
                        bool hide = !Native.IsVisible(h) || fullscreen.Contains(Native.MonitorOf(h)) || b.Segments.Count == 0;
                        if (hide != b.Hidden)
                        {
                            b.Hidden = hide;
                            Native.ShowNoActivate(pill, !hide);
                        }
                    }
                    if (moved || (zcheck && Native.PrevWindow(pill) != h))
                        Native.PlaceBelow(pill, h, r);
                }
            }
            catch (Exception ex) { Store.Log(ex); }
            finally { Monitor.Exit(gate); }
        }

        static bool SameList(List<NRect> a, List<NRect> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (a[i].X != b[i].X || a[i].Y != b[i].Y || a[i].W != b[i].W || a[i].H != b[i].H) return false;
            return true;
        }

        /// <summary>
        /// Lê pela Automação de Interface onde estão os botões da barra. Quando a barra está
        /// escondida (ocultar automaticamente), a árvore some: devolve null e mantém o último layout.
        /// </summary>
        List<NRect> ReadSegments(Bar b)
        {
            List<NRect> raw = new List<NRect>();
            try
            {
                AutomationElement root = AutomationElement.FromHandle(b.Hwnd);
                Collect(root, 0, raw);
            }
            catch { return null; }
            if (raw.Count == 0) return null;

            bool hz = b.Horizontal;
            // Para relativo à barra e só no eixo principal
            List<KeyValuePair<int, int>> spans = new List<KeyValuePair<int, int>>();
            foreach (NRect e in raw)
            {
                int s = hz ? e.X - b.Rect.X : e.Y - b.Rect.Y;
                int len = hz ? e.W : e.H;
                if (len <= 0) continue;
                spans.Add(new KeyValuePair<int, int>(s, s + len));
            }
            spans.Sort((x, y) => x.Key.CompareTo(y.Key));

            List<KeyValuePair<int, int>> merged = new List<KeyValuePair<int, int>>();
            foreach (KeyValuePair<int, int> sp in spans)
            {
                if (merged.Count > 0 && sp.Key - merged[merged.Count - 1].Value <= MergeGap)
                {
                    KeyValuePair<int, int> last = merged[merged.Count - 1];
                    merged[merged.Count - 1] = new KeyValuePair<int, int>(last.Key, Math.Max(last.Value, sp.Value));
                }
                else merged.Add(sp);
            }

            int main = hz ? b.Rect.W : b.Rect.H;
            int cross = hz ? b.Rect.H : b.Rect.W;
            List<NRect> result = new List<NRect>();
            foreach (KeyValuePair<int, int> m in merged)
            {
                int s0 = Math.Max(0, m.Key - Pad);
                int s1 = Math.Min(main, m.Value + Pad);
                result.Add(hz ? new NRect(s0, Inset, s1 - s0, cross - 2 * Inset)
                              : new NRect(Inset, s0, cross - 2 * Inset, s1 - s0));
            }
            return result;
        }

        void Collect(AutomationElement e, int depth, List<NRect> raw)
        {
            if (depth > 5) return;
            TreeWalker w = TreeWalker.RawViewWalker;
            AutomationElement c = w.GetFirstChild(e);
            while (c != null)
            {
                AutomationElement.AutomationElementInformation info = c.Current;
                string id = info.AutomationId ?? "";
                string cls = info.ClassName ?? "";
                if (id == "TaskbarFrameRepeater")
                {
                    Add(raw, info.BoundingRectangle);
                }
                else if (id == "SystemTrayIcon")
                {
                    if (showTray && cls != "SystemTray.ShowDesktopButton") Add(raw, info.BoundingRectangle);
                }
                else if (info.ControlType == ControlType.Button && depth >= 3)
                {
                    // Botões soltos fora do grupo de apps, ex.: Widgets
                    Add(raw, info.BoundingRectangle);
                }
                else if (info.ControlType == ControlType.Pane || info.ControlType == ControlType.Group || info.ControlType == ControlType.Custom)
                {
                    if (cls != "TrayNotifyWnd" && cls != "ReBarWindow32") Collect(c, depth + 1, raw);
                }
                c = w.GetNextSibling(c);
            }
        }

        static void Add(List<NRect> raw, Rect r)
        {
            if (r.IsEmpty || r.Width < 2 || r.Height < 2 || double.IsInfinity(r.Width)) return;
            raw.Add(new NRect((int)Math.Round(r.X), (int)Math.Round(r.Y), (int)Math.Round(r.Width), (int)Math.Round(r.Height)));
        }

        void SetRegion(Bar b)
        {
            IntPtr rgn = IntPtr.Zero;
            foreach (NRect s in b.Segments)
            {
                int rad = Math.Max(0, Math.Min(radius, Math.Min(s.W, s.H) / 2));
                IntPtr part = Native.CreateRoundRectRgn(s.X, s.Y, s.R + 1, s.B + 1, rad * 2, rad * 2);
                if (rgn == IntPtr.Zero) rgn = part;
                else { Native.CombineRgn(rgn, rgn, part, 2 /*RGN_OR*/); Native.DeleteObject(part); }
            }
            if (rgn != IntPtr.Zero && b.Peek.W > 0 && b.Peek.H > 0)
            {
                IntPtr strip = Native.CreateRoundRectRgn(b.Peek.X, b.Peek.Y, b.Peek.R + 1, b.Peek.B + 1, 0, 0);
                Native.CombineRgn(rgn, rgn, strip, 2);
                Native.DeleteObject(strip);
            }
            if (rgn != IntPtr.Zero && Native.SetWindowRgn(b.Hwnd, rgn, true) == 0) Native.DeleteObject(rgn);
        }

        static void ClearRegion(IntPtr h) { Native.SetWindowRgn(h, IntPtr.Zero, true); }

        /// <summary>Remove o recorte de todas as barras (usado ao sair ou em caso de erro).</summary>
        public static void ResetRegions()
        {
            try { foreach (IntPtr h in Native.GetTaskbars()) ClearRegion(h); } catch { }
        }

        // ================================================================
        //  Janelas do fundo do dock (thread da interface)
        // ================================================================

        void PostCreatePill(Bar b) { ui.BeginInvoke(new Action(() => CreatePill(b))); }
        void PostClosePill(IntPtr bar) { ui.BeginInvoke(new Action(() => ClosePill(bar))); }
        void PostDraw(Bar b) { ui.BeginInvoke(new Action(() => Draw(b))); }

        void CreatePill(Bar b)
        {
            if (!on || pills.ContainsKey(b.Hwnd)) return;
            Window w = new Window
            {
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ShowInTaskbar = false,
                ShowActivated = false,
                Topmost = true,
                ResizeMode = ResizeMode.NoResize,
                Left = -32000, Top = -32000, Width = 10, Height = 10,
                Title = "Taskbar Studio Dock",
                Content = new Canvas(),
                Focusable = false,
            };
            w.SourceInitialized += (o, e) =>
            {
                IntPtr h = new WindowInteropHelper(w).Handle;
                Native.MakeOverlay(h);
            };
            w.Show();
            pills[b.Hwnd] = w;
            b.Pill = new WindowInteropHelper(w).Handle;
            b.RegionKey = null;
            Draw(b);
        }

        void ClosePill(IntPtr bar)
        {
            Window w;
            if (!pills.TryGetValue(bar, out w)) return;
            pills.Remove(bar);
            try { w.Close(); } catch { }
        }

        void CloseAllPills()
        {
            foreach (Window w in new List<Window>(pills.Values)) { try { w.Close(); } catch { } }
            pills.Clear();
        }

        void RedrawAllPills()
        {
            List<Bar> list;
            lock (gate) list = new List<Bar>(bars.Values);
            foreach (Bar b in list) Draw(b);
        }

        void Draw(Bar b)
        {
            Window w;
            if (!pills.TryGetValue(b.Hwnd, out w)) return;
            Canvas canvas = (Canvas)w.Content;
            canvas.Children.Clear();

            double scale = 1;
            PresentationSource src = PresentationSource.FromVisual(w);
            if (src != null && src.CompositionTarget != null) scale = src.CompositionTarget.TransformFromDevice.M11;

            List<NRect> segs;
            Color f, s; bool sh; int rad;
            lock (gate) { segs = new List<NRect>(b.Segments); f = fill; s = stroke; sh = shadow; rad = radius; }

            foreach (NRect r in segs)
            {
                double cr = Math.Min(rad, Math.Min(r.W, r.H) / 2.0) * scale;
                Border pill = new Border
                {
                    Width = r.W * scale,
                    Height = r.H * scale,
                    CornerRadius = new CornerRadius(cr),
                    Background = new SolidColorBrush(f),
                    BorderBrush = new SolidColorBrush(s),
                    BorderThickness = new Thickness(1),
                    SnapsToDevicePixels = true,
                };
                if (sh) pill.Effect = new DropShadowEffect { BlurRadius = 10, ShadowDepth = 1, Direction = 270, Opacity = 0.35, Color = Colors.Black };
                Canvas.SetLeft(pill, r.X * scale);
                Canvas.SetTop(pill, r.Y * scale);
                canvas.Children.Add(pill);
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                on = false;
                if (timer != null) { timer.Dispose(); timer = null; }
                foreach (Bar b in bars.Values) ClearRegion(b.Hwnd);
                bars.Clear();
            }
            if (ui.CheckAccess()) CloseAllPills();
            ResetRegions();
        }
    }
}
