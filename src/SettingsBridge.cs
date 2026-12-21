using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Automation;

namespace TaskbarStudio
{
    /// <summary>
    /// Lê e altera opções pelo próprio app Configurações do Windows, usando a automação de
    /// interface (os mesmos IDs que leitores de tela usam). É o caminho oficial: nas versões
    /// recentes do Windows 11 a barra de tarefas não lê mais os valores antigos do registro.
    /// A janela do Configurações é aberta fora da tela e fechada no fim, se não estava aberta antes.
    /// </summary>
    public static class SettingsBridge
    {
        public class Result
        {
            public readonly Dictionary<string, int> Values = new Dictionary<string, int>();
            public readonly HashSet<string> Disabled = new HashSet<string>();
            public readonly List<string> Failed = new List<string>();
        }

        [DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        const uint SWP_NOSIZE = 0x0001, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;
        static readonly object gate = new object();

        /// <summary>Lê o valor atual de cada opção.</summary>
        public static Result Read(IEnumerable<Tweak> tweaks)
        {
            return Run(tweaks.Select(t => new KeyValuePair<Tweak, int>(t, -1)).ToList(), false);
        }

        /// <summary>Aplica os valores (índices) e devolve o que ficou valendo.</summary>
        public static Result Apply(List<KeyValuePair<Tweak, int>> changes)
        {
            return Run(changes, true);
        }

        static Result Run(List<KeyValuePair<Tweak, int>> items, bool write)
        {
            lock (gate)
            {
                Result res = new Result();
                List<KeyValuePair<Tweak, int>> todo = items.Where(kv => kv.Key != null && kv.Key.SettingsId != null).ToList();
                if (todo.Count == 0) return res;

                bool wasOpen = FindSettingsWindow() != null;
                AutomationElement window = null;
                try
                {
                    foreach (IGrouping<string, KeyValuePair<Tweak, int>> page in todo.GroupBy(kv => kv.Key.SettingsPage))
                    {
                        window = OpenPage(page.Key, page.First().Key.SettingsId, wasOpen);
                        foreach (KeyValuePair<Tweak, int> kv in page)
                        {
                            Tweak t = kv.Key;
                            try
                            {
                                AutomationElement el = window == null ? null : FindById(window, t.SettingsId, 2500);
                                if (el == null) { res.Failed.Add(t.Id); continue; }
                                if (!el.Current.IsEnabled)
                                {
                                    res.Disabled.Add(t.Id);
                                    if (write) res.Failed.Add(t.Id);
                                    int? cur0 = ReadValue(el, t);
                                    if (cur0.HasValue) res.Values[t.Id] = cur0.Value;
                                    continue;
                                }
                                if (write)
                                {
                                    if (!WriteValue(el, t, kv.Value)) { res.Failed.Add(t.Id); continue; }
                                    Thread.Sleep(150);
                                }
                                int? cur = ReadValue(el, t);
                                if (cur.HasValue) res.Values[t.Id] = cur.Value;
                                else if (write) res.Values[t.Id] = kv.Value;
                            }
                            catch
                            {
                                res.Failed.Add(t.Id);
                            }
                        }
                    }
                }
                finally
                {
                    if (!wasOpen)
                    {
                        AutomationElement w = window ?? FindSettingsWindow();
                        if (w != null)
                        {
                            try { ((WindowPattern)w.GetCurrentPattern(WindowPattern.Pattern)).Close(); } catch { }
                        }
                    }
                }
                return res;
            }
        }

        // ---------------------------------------------------------------- janela

        static AutomationElement FindSettingsWindow()
        {
            HashSet<int> pids = new HashSet<int>(Process.GetProcessesByName("SystemSettings").Select(p => p.Id));
            if (pids.Count == 0) return null;
            AutomationElementCollection frames = AutomationElement.RootElement.FindAll(TreeScope.Children,
                new PropertyCondition(AutomationElement.ClassNameProperty, "ApplicationFrameWindow"));
            foreach (AutomationElement f in frames)
            {
                try
                {
                    AutomationElement core = f.FindFirst(TreeScope.Children,
                        new PropertyCondition(AutomationElement.ClassNameProperty, "Windows.UI.Core.CoreWindow"));
                    if (core != null && pids.Contains(core.Current.ProcessId)) return f;
                }
                catch { }
            }
            return null;
        }

        static AutomationElement OpenPage(string uri, string probeId, bool wasOpen)
        {
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
            DateTime end = DateTime.Now.AddSeconds(12);
            bool moved = false;
            while (DateTime.Now < end)
            {
                AutomationElement w = FindSettingsWindow();
                if (w != null)
                {
                    if (!wasOpen && !moved)
                    {
                        try
                        {
                            IntPtr h = new IntPtr(w.Current.NativeWindowHandle);
                            SetWindowPos(h, IntPtr.Zero, -32000, -32000, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
                            moved = true;
                        }
                        catch { }
                    }
                    AutomationElement probe = w.FindFirst(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.AutomationIdProperty, probeId));
                    if (probe != null) return w;
                }
                Thread.Sleep(200);
            }
            return FindSettingsWindow();
        }

        static AutomationElement FindById(AutomationElement window, string id, int timeoutMs)
        {
            PropertyCondition cond = new PropertyCondition(AutomationElement.AutomationIdProperty, id);
            DateTime start = DateTime.Now;
            bool expanded = false;
            while ((DateTime.Now - start).TotalMilliseconds < timeoutMs)
            {
                AutomationElement e = window.FindFirst(TreeScope.Descendants, cond);
                if (e != null) return e;
                if (!expanded)
                {
                    ExpandSections(window);
                    expanded = true;
                }
                Thread.Sleep(200);
            }
            return null;
        }

        /// <summary>Abre as seções recolhidas ("Comportamentos da barra", etc.).</summary>
        static void ExpandSections(AutomationElement window)
        {
            AutomationElementCollection buttons = window.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "EntityItemButton"));
            foreach (AutomationElement b in buttons)
            {
                try
                {
                    object p;
                    if (!b.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out p)) continue;
                    ExpandCollapsePattern ec = (ExpandCollapsePattern)p;
                    if (ec.Current.ExpandCollapseState == ExpandCollapseState.Collapsed)
                    {
                        ec.Expand();
                        Thread.Sleep(250);
                    }
                }
                catch { }
            }
        }

        // ---------------------------------------------------------------- valores

        static int? ReadValue(AutomationElement el, Tweak t)
        {
            object p;
            if (t.Kind == TweakKind.Toggle)
            {
                if (!el.TryGetCurrentPattern(TogglePattern.Pattern, out p)) return null;
                return ((TogglePattern)p).Current.ToggleState == ToggleState.On ? 1 : 0;
            }
            List<AutomationElement> items = ComboItems(el);
            if (items == null) return null;
            int found = -1;
            for (int i = 0; i < items.Count; i++)
            {
                object sp;
                if (items[i].TryGetCurrentPattern(SelectionItemPattern.Pattern, out sp) &&
                    ((SelectionItemPattern)sp).Current.IsSelected) { found = i; break; }
            }
            Collapse(el);
            return found >= 0 ? found : (int?)null;
        }

        static bool WriteValue(AutomationElement el, Tweak t, int value)
        {
            object p;
            if (t.Kind == TweakKind.Toggle)
            {
                if (!el.TryGetCurrentPattern(TogglePattern.Pattern, out p)) return false;
                TogglePattern tp = (TogglePattern)p;
                bool on = tp.Current.ToggleState == ToggleState.On;
                if (on != (value == 1)) tp.Toggle();
                return true;
            }
            List<AutomationElement> items = ComboItems(el);
            if (items == null || value < 0 || value >= items.Count) { Collapse(el); return false; }
            object sp;
            if (!items[value].TryGetCurrentPattern(SelectionItemPattern.Pattern, out sp)) { Collapse(el); return false; }
            ((SelectionItemPattern)sp).Select();
            Thread.Sleep(200);
            Collapse(el);
            return true;
        }

        static List<AutomationElement> ComboItems(AutomationElement combo)
        {
            // Caixas de seleção precisam abrir para mostrar as opções; listas (ex.: posição da barra) não.
            object p;
            if (combo.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out p))
                ((ExpandCollapsePattern)p).Expand();
            else if (!combo.TryGetCurrentPattern(SelectionPattern.Pattern, out p))
                return null;
            PropertyCondition cond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem);
            for (int i = 0; i < 15; i++)
            {
                Thread.Sleep(120);
                AutomationElementCollection c = combo.FindAll(TreeScope.Descendants, cond);
                if (c.Count > 0) return c.Cast<AutomationElement>().ToList();
            }
            return null;
        }

        static void Collapse(AutomationElement combo)
        {
            try
            {
                object p;
                if (!combo.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out p)) return;
                ExpandCollapsePattern ec = (ExpandCollapsePattern)p;
                if (ec.Current.ExpandCollapseState == ExpandCollapseState.Expanded) ec.Collapse();
            }
            catch { }
        }
    }
}
