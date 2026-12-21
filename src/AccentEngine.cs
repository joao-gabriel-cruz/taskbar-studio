using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;

namespace TaskbarStudio
{
    public enum EffectMode { Default = 0, Clear = 1, Color = 2, Acrylic = 3, Blur = 4 }

    public class EffectSettings
    {
        public EffectMode Mode = EffectMode.Default;
        public byte R = 0x10, G = 0x10, B = 0x16;
        public int Opacity = 60;          // 0..100
        public bool MaxEnabled = false;   // visual diferente com janela maximizada
        public int MaxMode = 1;           // 0 = padrão do Windows, 1 = cor opaca
        public bool DockOn = false;       // barra no formato dock (estilo macOS)
        public bool DockTray = true;      // relógio e bandeja em um dock separado
        public int DockRadius = 14;       // arredondamento em pixels

        public EffectSettings Clone() { return (EffectSettings)MemberwiseClone(); }

        public string Hex { get { return string.Format("#{0:X2}{1:X2}{2:X2}", R, G, B); } }

        public static bool TryParseHex(string s, out byte r, out byte g, out byte b)
        {
            r = g = b = 0;
            if (s == null) return false;
            s = s.Trim().TrimStart('#');
            if (s.Length == 3) s = new string(new[] { s[0], s[0], s[1], s[1], s[2], s[2] });
            if (s.Length != 6) return false;
            int v;
            if (!int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)) return false;
            r = (byte)(v >> 16); g = (byte)(v >> 8); b = (byte)v;
            return true;
        }

        public void Write(IDictionary<string, string> d)
        {
            d["effect.mode"] = ((int)Mode).ToString(CultureInfo.InvariantCulture);
            d["effect.color"] = Hex;
            d["effect.opacity"] = Opacity.ToString(CultureInfo.InvariantCulture);
            d["effect.maxOn"] = MaxEnabled ? "1" : "0";
            d["effect.maxMode"] = MaxMode.ToString(CultureInfo.InvariantCulture);
            d["dock.on"] = DockOn ? "1" : "0";
            d["dock.tray"] = DockTray ? "1" : "0";
            d["dock.radius"] = DockRadius.ToString(CultureInfo.InvariantCulture);
        }

        public void Read(IDictionary<string, string> d)
        {
            string s; int i; byte r, g, b;
            if (d.TryGetValue("effect.mode", out s) && int.TryParse(s, out i) && i >= 0 && i <= 4)
                Mode = i == (int)EffectMode.Blur ? EffectMode.Acrylic : (EffectMode)i; // "Desfoque" saiu: fica preto no Windows 11 atual
            if (d.TryGetValue("effect.color", out s) && TryParseHex(s, out r, out g, out b)) { R = r; G = g; B = b; }
            if (d.TryGetValue("effect.opacity", out s) && int.TryParse(s, out i)) Opacity = Math.Max(0, Math.Min(100, i));
            if (d.TryGetValue("effect.maxOn", out s)) MaxEnabled = s == "1";
            if (d.TryGetValue("effect.maxMode", out s) && int.TryParse(s, out i)) MaxMode = i == 0 ? 0 : 1;
            if (d.TryGetValue("dock.on", out s)) DockOn = s == "1";
            if (d.TryGetValue("dock.tray", out s)) DockTray = s != "0";
            if (d.TryGetValue("dock.radius", out s) && int.TryParse(s, out i)) DockRadius = Math.Max(0, Math.Min(24, i));
        }
    }

    /// <summary>
    /// Aplica o efeito escolhido nas barras de tarefas e o reaplica continuamente,
    /// porque o Explorer restaura o visual padrão em vários momentos.
    /// </summary>
    public sealed class AccentEngine : IDisposable
    {
        const int IntervalMs = 30;
        readonly object gate = new object();
        EffectSettings settings = new EffectSettings();
        Timer timer;
        int tick;
        HashSet<IntPtr> maxMonitors = new HashSet<IntPtr>();
        readonly Dictionary<IntPtr, int> lastState = new Dictionary<IntPtr, int>();
        readonly DockEngine dock = new DockEngine();

        public static bool NeedsTimer(EffectSettings s)
        {
            return s.DockOn || s.Mode != EffectMode.Default || (s.MaxEnabled && s.MaxMode == 1);
        }

        public void Update(EffectSettings s)
        {
            bool needs;
            lock (gate)
            {
                settings = s.Clone();
                lastState.Clear();
                tick = 0;
                needs = NeedsTimer(settings);
                if (needs && timer == null) timer = new Timer(Tick, null, 0, IntervalMs);
                if (!needs && timer != null) { timer.Dispose(); timer = null; }
            }
            if (!needs) ResetAll();
            dock.Update(s, Tweaks.Get("colormode").Current() == 0);
        }

        void Tick(object state)
        {
            if (!Monitor.TryEnter(gate)) return;
            try
            {
                EffectSettings cur = settings;
                bool useMax = cur.MaxEnabled && !cur.DockOn;
                if (useMax && (tick++ % 8 == 0)) maxMonitors = Native.MonitorsWithMaximizedWindow();
                foreach (IntPtr h in Native.GetTaskbars())
                {
                    bool max = useMax && maxMonitors.Contains(Native.MonitorOf(h));
                    int accent; uint color;
                    Compute(cur, max, out accent, out color);
                    int last;
                    if (accent == 0 && lastState.TryGetValue(h, out last) && last == 0) continue;
                    Native.SetAccent(h, accent, color);
                    lastState[h] = accent;
                }
            }
            catch { }
            finally { Monitor.Exit(gate); }
        }

        static uint Abgr(byte a, byte r, byte g, byte b)
        {
            return ((uint)a << 24) | ((uint)b << 16) | ((uint)g << 8) | r;
        }

        static void Compute(EffectSettings c, bool maximized, out int accent, out uint color)
        {
            byte a = (byte)Math.Round(c.Opacity * 2.55);
            // No modo dock a barra fica transparente: quem desenha o fundo é o dock.
            if (c.DockOn) { accent = 2; color = 0; return; }
            if (maximized)
            {
                if (c.MaxMode == 0) { accent = 0; color = 0; }
                else { accent = 2; color = Abgr(255, c.R, c.G, c.B); }
                return;
            }
            switch (c.Mode)
            {
                case EffectMode.Clear: accent = 2; color = 0; break;
                case EffectMode.Color: accent = 2; color = Abgr(a, c.R, c.G, c.B); break;
                case EffectMode.Acrylic: accent = 4; color = Abgr(Math.Max(a, (byte)1), c.R, c.G, c.B); break;
                // Sem "Desfoque": o blur clássico (estado 3) e o acrílico sem tom ficam pretos no
                // Windows 11 atual. Para desfocar, use Acrílico com opacidade baixa.
                default: accent = 0; color = 0; break;
            }
        }

        public static void ResetAll()
        {
            try
            {
                foreach (IntPtr h in Native.GetTaskbars()) Native.SetAccent(h, 0, 0);
            }
            catch { }
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (timer != null) { timer.Dispose(); timer = null; }
            }
            dock.Dispose();
            ResetAll();
        }
    }
}
