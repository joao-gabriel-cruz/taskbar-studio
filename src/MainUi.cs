using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WF = System.Windows.Forms;
using SD = System.Drawing;

namespace TaskbarStudio
{
    public class MainUi
    {
        static readonly string[][] NavItems =
        {
            new[] { "\uE771", "Aparência", "Efeito, cor e transparência da barra de tarefas" },
            new[] { "\uECA5", "Layout", "Alinhamento, tamanho, agrupamento e vários monitores" },
            new[] { "\uE71D", "Itens da barra", "Escolha o que aparece na barra e perto do relógio" },
            new[] { "\uE8F1", "Perfis e estilos", "Estilos prontos, perfis salvos e backup" },
            new[] { "\uE713", "Configurações", "Inicialização, bandeja e ferramentas" },
        };

        static readonly string[] EffectNames = { "Padrão do Windows", "Transparente", "Cor", "Acrílico" };
        static readonly string[] MaxModeNames = { "Visual padrão do Windows", "Cor sólida (opaca)" };
        static readonly string[] SwatchColors =
        {
            "#000000", "#1C1C1E", "#3A3A3C", "#FFFFFF", "#0B1026", "#1E3A8A", "#2563EB", "#0EA5E9",
            "#14B8A6", "#10B981", "#84CC16", "#F59E0B", "#F97316", "#EF4444", "#EC4899", "#8B5CF6",
        };

        readonly Application app;
        readonly AccentEngine engine = new AccentEngine();
        readonly EffectSettings eff = new EffectSettings();
        readonly Dictionary<string, string> cfg;
        readonly Dictionary<string, Action> refreshers = new Dictionary<string, Action>();
        Window win;
        StackPanel[] pages;
        bool loading, reallyExit, minimizeToTray = true;
        WF.NotifyIcon tray;
        WF.ToolStripMenuItem[] trayEffectItems;
        WF.ToolStripMenuItem trayDockItem;
        DispatcherTimer saveTimer, toastTimer, clockTimer;

        RadioButton[] effectButtons, maxButtons, shapeButtons;
        static readonly string[] ShapeNames = { "Barra inteira", "Dock (estilo Mac)" };
        readonly List<Border> swatchBorders = new List<Border>();

        // Opções aplicadas pelo app Configurações do Windows
        readonly Dictionary<string, int> pending = new Dictionary<string, int>();
        readonly List<TextBlock> syncLabels = new List<TextBlock>();
        readonly List<Button> syncButtons = new List<Button>();
        DispatcherTimer applyTimer;
        bool bridgeBusy, syncedThisSession;

        public MainUi(Application app)
        {
            this.app = app;
            Directory.CreateDirectory(Store.Dir);
            cfg = Store.ReadIni(Store.ConfigPath);
            eff.Read(cfg);
            string v;
            if (cfg.TryGetValue("app.tray", out v)) minimizeToTray = v != "0";
            foreach (KeyValuePair<string, string> kv in cfg)
            {
                int n;
                if (kv.Key.StartsWith("win.") && Tweaks.Get(kv.Key.Substring(4)) != null && int.TryParse(kv.Value, out n))
                    Tweaks.Cache[kv.Key.Substring(4)] = n;
            }

            LoadWindow();
            BuildTray();
            engine.Update(eff);
            UpdateEngineStatus();
        }

        // ================================================================
        //  Janela
        // ================================================================

        T F<T>(string name) where T : class { return win.FindName(name) as T; }
        T Res<T>(string key) where T : class { return win.FindResource(key) as T; }

        void LoadWindow()
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("TaskbarStudio.MainWindow.xaml"))
                win = (Window)XamlReader.Load(s);

            win.SourceInitialized += (o, e) =>
                Native.UseDarkTitleBar(new WindowInteropHelper(win).Handle, 0x001F1B1B);
            win.Icon = AppIconSource();
            win.Closing += OnClosing;

            pages = new[] { F<StackPanel>("PageAppearance"), F<StackPanel>("PageLayout"), F<StackPanel>("PageItems"),
                            F<StackPanel>("PageProfiles"), F<StackPanel>("PageSettings") };

            Grid preview = F<Grid>("PreviewRoot");
            preview.SizeChanged += (o, e) =>
                preview.Clip = new RectangleGeometry(new Rect(e.NewSize), 11, 11);

            saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            saveTimer.Tick += (o, e) => { saveTimer.Stop(); SaveConfig(); };

            clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            clockTimer.Tick += (o, e) => UpdateClock();
            clockTimer.Start();

            BuildNav();
            BuildAppearance();
            BuildTweakPage(F<StackPanel>("PageLayout"), "layout");
            BuildTweakPage(F<StackPanel>("PageItems"), "items");
            BuildProfiles();
            BuildSettings();

            applyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            applyTimer.Tick += (o, e) => { applyTimer.Stop(); FlushPending(); };

            F<Button>("BtnCloseConflict").Click += (o, e) => CloseConflictingApp();
            F<Button>("BtnSideRestart").Click += (o, e) => RestartExplorer();
            F<Button>("BtnBannerRestart").Click += (o, e) => RestartExplorer();
            F<Button>("BtnBannerDismiss").Click += (o, e) => ShowBanner(false);

            win.Activated += (o, e) => { if (!bridgeBusy) RefreshAll(); UpdateConflictWarning(); };
            RefreshAll();
            UpdateConflictWarning();
        }

        public void ShowWindow()
        {
            if (!win.IsVisible) win.Show();
            if (win.WindowState == WindowState.Minimized) win.WindowState = WindowState.Normal;
            win.Activate();
            win.Topmost = true;
            win.Topmost = false;
            win.Focus();
        }

        void OnClosing(object sender, CancelEventArgs e)
        {
            if (reallyExit) return;
            e.Cancel = true;
            if (minimizeToTray)
            {
                win.Hide();
                string shown;
                if (!cfg.TryGetValue("app.trayHint", out shown))
                {
                    tray.ShowBalloonTip(4000, "Taskbar Studio continua aberto",
                        "Ele fica na bandeja para manter o visual da barra. Clique com o botão direito no ícone para sair.",
                        WF.ToolTipIcon.Info);
                    cfg["app.trayHint"] = "1";
                    SaveConfig();
                }
            }
            else Exit();
        }

        public void Exit()
        {
            reallyExit = true;
            try { SaveConfig(); } catch { }
            engine.Dispose();
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
            win.Close();
            app.Shutdown();
        }

        static Stream IconStream()
        {
            return Assembly.GetExecutingAssembly().GetManifestResourceStream("TaskbarStudio.app.ico");
        }

        static ImageSource AppIconSource()
        {
            try
            {
                using (Stream s = IconStream())
                {
                    BitmapDecoder d = BitmapDecoder.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    return d.Frames.OrderBy(f => Math.Abs(f.PixelWidth - 32)).First();
                }
            }
            catch { return null; }
        }

        // ================================================================
        //  Navegação
        // ================================================================

        void BuildNav()
        {
            StackPanel host = F<StackPanel>("NavHost");
            for (int i = 0; i < NavItems.Length; i++)
            {
                int idx = i;
                RadioButton rb = new RadioButton
                {
                    Style = Res<Style>("Nav"),
                    GroupName = "nav",
                    Tag = NavItems[i][0],
                    Content = NavItems[i][1],
                };
                rb.Checked += (o, e) => ShowPage(idx);
                host.Children.Add(rb);
                if (i == 0) rb.IsChecked = true;
            }
        }

        void ShowPage(int idx)
        {
            for (int j = 0; j < pages.Length; j++)
                pages[j].Visibility = j == idx ? Visibility.Visible : Visibility.Collapsed;
            F<TextBlock>("PageTitle").Text = NavItems[idx][1];
            F<TextBlock>("PageSubtitle").Text = NavItems[idx][2];
            F<ScrollViewer>("Scroll").ScrollToTop();
            // Na primeira visita às páginas de layout/itens, lê o estado real do Windows.
            if ((idx == 1 || idx == 2) && !syncedThisSession && !bridgeBusy) SyncFromWindows();
        }

        // ================================================================
        //  Linhas de configuração
        // ================================================================

        Border Row(string glyph, string title, string desc, FrameworkElement control, bool below, bool restart)
        {
            Border card = new Border { Style = Res<Style>("Card") };
            Grid g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            TextBlock icon = new TextBlock
            {
                Text = glyph,
                Style = Res<Style>("Glyph"),
                FontSize = 20,
                Width = 24,
                Margin = new Thickness(0, 0, 16, 0),
                Foreground = Res<Brush>("Sub"),
            };
            if (below) { icon.VerticalAlignment = VerticalAlignment.Top; icon.Margin = new Thickness(0, 2, 16, 0); }
            g.Children.Add(icon);

            StackPanel texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(texts, 1);
            StackPanel titleLine = new StackPanel { Orientation = Orientation.Horizontal };
            titleLine.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center });
            if (restart)
            {
                Border badge = new Border
                {
                    CornerRadius = new CornerRadius(4),
                    Background = new SolidColorBrush(Color.FromArgb(0x30, 0xF5, 0x9E, 0x0B)),
                    Padding = new Thickness(6, 1, 6, 2),
                    Margin = new Thickness(10, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = "requer reiniciar o Explorer",
                        FontSize = 11,
                        Foreground = new SolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x24)),
                    },
                };
                titleLine.Children.Add(badge);
            }
            texts.Children.Add(titleLine);
            if (!string.IsNullOrEmpty(desc))
                texts.Children.Add(new TextBlock { Text = desc, Style = Res<Style>("RowDesc") });
            g.Children.Add(texts);

            if (control != null)
            {
                if (below)
                {
                    Grid.SetRow(control, 1);
                    Grid.SetColumn(control, 1);
                    Grid.SetColumnSpan(control, 2);
                    control.Margin = new Thickness(-2, 12, 0, 0);
                }
                else
                {
                    Grid.SetColumn(control, 2);
                    control.VerticalAlignment = VerticalAlignment.Center;
                    control.Margin = new Thickness(20, 0, 0, 0);
                }
                g.Children.Add(control);
            }
            card.Child = g;
            return card;
        }

        TextBlock Header(string text, bool first)
        {
            TextBlock h = new TextBlock { Text = text, Style = Res<Style>("H2") };
            if (first) h.Margin = new Thickness(2, 14, 0, 10);
            return h;
        }

        FrameworkElement TweakControl(Tweak t, out bool below)
        {
            if (t.Kind == TweakKind.Toggle)
            {
                below = false;
                CheckBox cb = new CheckBox { Style = Res<Style>("Switch") };
                System.Windows.Automation.AutomationProperties.SetName(cb, t.Title);
                RoutedEventHandler h = (o, e) =>
                {
                    if (!loading) SetTweak(t, cb.IsChecked == true ? 1 : 0);
                };
                cb.Checked += h;
                cb.Unchecked += h;
                refreshers[t.Id] = () =>
                {
                    cb.IsChecked = t.Current() == 1;
                    cb.IsEnabled = !t.Unavailable;
                    cb.ToolTip = t.Unavailable ? "Indisponível neste computador agora (ex.: só há um monitor)." : null;
                };
                return cb;
            }

            below = t.Labels.Length > 2;
            WrapPanel wp = new WrapPanel();
            List<RadioButton> buttons = new List<RadioButton>();
            for (int i = 0; i < t.Labels.Length; i++)
            {
                int val = i;
                RadioButton rb = new RadioButton { Style = Res<Style>("Seg"), Content = t.Labels[i], GroupName = "tw_" + t.Id };
                rb.Checked += (o, e) => { if (!loading) SetTweak(t, val); };
                wp.Children.Add(rb);
                buttons.Add(rb);
            }
            refreshers[t.Id] = () =>
            {
                int cur = t.Current();
                for (int i = 0; i < buttons.Count; i++) buttons[i].IsChecked = i == cur;
                wp.IsEnabled = !t.Unavailable;
                wp.Opacity = t.Unavailable ? 0.5 : 1;
                wp.ToolTip = t.Unavailable ? "Indisponível neste computador agora (ex.: só há um monitor)." : null;
            };
            return wp;
        }

        void AddTweakRows(Panel host, IEnumerable<Tweak> tweaks, bool withHeaders)
        {
            string section = null;
            bool first = true;
            foreach (Tweak t in tweaks)
            {
                if (withHeaders && t.Section != section)
                {
                    section = t.Section;
                    host.Children.Add(Header(section, first));
                    first = false;
                }
                bool below;
                FrameworkElement ctl = TweakControl(t, out below);
                host.Children.Add(Row(t.Icon, t.Title, t.Description, ctl, below, t.NeedsRestart));
            }
        }

        void BuildTweakPage(StackPanel page, string group)
        {
            page.Children.Add(SyncBar());
            AddTweakRows(page, Tweaks.All.Where(t => t.Group == group), true);
        }

        /// <summary>Faixa que explica de onde vêm os valores e permite reler do Windows.</summary>
        Border SyncBar()
        {
            Border bar = new Border
            {
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Color.FromArgb(0x14, 0x5B, 0x8D, 0xEF)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0x5B, 0x8D, 0xEF)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(16, 10, 12, 10),
                Margin = new Thickness(0, 14, 0, 0),
            };
            DockPanel dp = new DockPanel();
            Button refresh = new Button { Style = Res<Style>("Btn") };
            StackPanel bc = new StackPanel { Orientation = Orientation.Horizontal };
            bc.Children.Add(new TextBlock { Text = "\uE895", Style = Res<Style>("Glyph"), FontSize = 13, Margin = new Thickness(0, 0, 8, 0) });
            bc.Children.Add(new TextBlock { Text = "Ler do Windows" });
            refresh.Content = bc;
            refresh.Click += (o, e) => SyncFromWindows();
            System.Windows.Automation.AutomationProperties.SetName(refresh, "Ler do Windows");
            DockPanel.SetDock(refresh, Dock.Right);
            refresh.Margin = new Thickness(12, 0, 0, 0);
            refresh.VerticalAlignment = VerticalAlignment.Center;
            dp.Children.Add(refresh);
            syncButtons.Add(refresh);

            StackPanel texts = new StackPanel();
            texts.Children.Add(new TextBlock
            {
                Text = "Estas opções são aplicadas pelo próprio app Configurações do Windows, que pode abrir por um instante. " +
                       "Se a barra ficar com algo faltando depois de uma mudança, use \"Reiniciar Explorer\".",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13,
            });
            TextBlock when = new TextBlock { Style = Res<Style>("RowDesc") };
            texts.Children.Add(when);
            syncLabels.Add(when);
            dp.Children.Add(texts);
            bar.Child = dp;
            UpdateSyncLabels();
            return bar;
        }

        void UpdateSyncLabels()
        {
            string s;
            DateTime dt;
            string text = cfg.TryGetValue("win.syncedAt", out s) && DateTime.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out dt)
                ? "Valores lidos do Windows em " + dt.ToString("dd/MM 'às' HH:mm") + "."
                : "Ainda não lidos do Windows.";
            foreach (TextBlock l in syncLabels) l.Text = text;
            foreach (Button b in syncButtons) b.IsEnabled = !bridgeBusy;
        }

        void SetTweak(Tweak t, int v)
        {
            if (t.ViaSettings)
            {
                // Atualiza a tela na hora e junta cliques seguidos numa única ida ao Configurações.
                Tweaks.Cache[t.Id] = v;
                pending[t.Id] = v;
                UpdatePreview();
                ShowBusy("Mudança na fila: \"" + t.Title + "\"…");
                applyTimer.Stop();
                applyTimer.Start();
                return;
            }
            try
            {
                if (t.Setter != null) t.Setter(v);
                else t.WriteRegistry(v);
            }
            catch (Exception ex)
            {
                bool denied = ex is UnauthorizedAccessException || ex is System.Security.SecurityException;
                Toast(denied
                    ? "O Windows bloqueou \"" + t.Title + "\" (opção protegida pelo sistema)."
                    : "Não foi possível alterar \"" + t.Title + "\": " + ex.Message, true);
                Refresh(t.Id);
                return;
            }
            Broadcast(t.Broadcast);
            if (t.NeedsRestart) ShowBanner(true);
            UpdatePreview();
            Toast(t.Title + ": aplicado", false);
        }

        // ---------- Ponte com o app Configurações ----------

        void FlushPending()
        {
            if (pending.Count == 0) { if (!bridgeBusy) ShowBusy(null); return; }
            if (bridgeBusy) { applyTimer.Start(); return; }
            List<KeyValuePair<Tweak, int>> batch = pending
                .Select(kv => new KeyValuePair<Tweak, int>(Tweaks.Get(kv.Key), kv.Value)).ToList();
            pending.Clear();
            ApplyViaSettings(batch, null);
        }

        void ApplyViaSettings(List<KeyValuePair<Tweak, int>> batch, Action<List<string>> done)
        {
            RunBridge("Aplicando pelo app Configurações do Windows…",
                () => SettingsBridge.Apply(batch),
                r =>
                {
                    List<string> failedTitles = new List<string>();
                    HashSet<string> areas = new HashSet<string>();
                    foreach (KeyValuePair<Tweak, int> kv in batch)
                    {
                        Tweak t = kv.Key;
                        if (r.Disabled.Contains(t.Id)) t.Unavailable = true;
                        if (!r.Failed.Contains(t.Id)) continue;
                        // Alternativa para Windows antigos: valor no registro.
                        bool ok = false;
                        if (!t.Unavailable && t.RegPath != null)
                        {
                            try { ok = t.WriteRegistry(kv.Value); if (t.Broadcast != null) areas.Add(t.Broadcast); }
                            catch { ok = false; }
                        }
                        if (!ok && !t.Unavailable)
                        {
                            Tweaks.Cache.Remove(t.Id);
                            failedTitles.Add(t.Title);
                        }
                    }
                    foreach (KeyValuePair<string, int> kv in r.Values) Tweaks.Cache[kv.Key] = kv.Value;
                    foreach (string a in areas) Broadcast(a);
                    SaveConfig();
                    RefreshAll();
                    if (done != null) done(failedTitles);
                    else if (failedTitles.Count > 0)
                        Toast("Não deu para aplicar: " + string.Join(", ", failedTitles) + ".", true);
                    else
                        Toast(batch.Count == 1 ? batch[0].Key.Title + ": aplicado" : batch.Count + " opções aplicadas", false);
                });
        }

        void SyncFromWindows()
        {
            if (bridgeBusy) return;
            syncedThisSession = true;
            List<Tweak> list = Tweaks.All.Where(t => t.ViaSettings).ToList();
            RunBridge("Lendo as configurações atuais do Windows…",
                () => SettingsBridge.Read(list),
                r =>
                {
                    foreach (Tweak t in list) t.Unavailable = r.Disabled.Contains(t.Id);
                    foreach (KeyValuePair<string, int> kv in r.Values) Tweaks.Cache[kv.Key] = kv.Value;
                    cfg["win.syncedAt"] = DateTime.Now.ToString("o");
                    SaveConfig();
                    UpdateSyncLabels();
                    EnsureBackup();
                    RebuildBackupRow();
                    RefreshAll();
                    int missing = list.Count(t => !r.Values.ContainsKey(t.Id));
                    if (missing > 0)
                        Toast("Lido do Windows. " + missing + " opção(ões) não foram encontradas nesta versão do Windows.", true);
                    else
                        Toast("Configurações lidas do Windows", false);
                });
        }

        void RunBridge<T>(string busyText, Func<T> work, Action<T> done)
        {
            bridgeBusy = true;
            ShowBusy(busyText);
            UpdateSyncLabels();
            ThreadPool.QueueUserWorkItem(_ =>
            {
                T result = default(T);
                Exception error = null;
                try { result = work(); }
                catch (Exception ex) { error = ex; }
                app.Dispatcher.BeginInvoke(new Action(() =>
                {
                    bridgeBusy = false;
                    ShowBusy(null);
                    UpdateSyncLabels();
                    if (error != null)
                    {
                        Store.Log(error);
                        Toast("Não foi possível falar com o app Configurações: " + error.Message, true);
                    }
                    else
                    {
                        try { done(result); }
                        catch (Exception ex) { Store.Log(ex); }
                    }
                    if (win.IsVisible) { win.Activate(); }
                    if (pending.Count > 0) applyTimer.Start();
                }));
            });
        }

        void ShowBusy(string text)
        {
            Border b = F<Border>("BusyBanner");
            RotateTransform rot = (RotateTransform)F<TextBlock>("BusySpinner").RenderTransform;
            if (text == null)
            {
                b.Visibility = Visibility.Collapsed;
                rot.BeginAnimation(RotateTransform.AngleProperty, null);
                return;
            }
            F<TextBlock>("BusyText").Text = text;
            if (b.Visibility == Visibility.Visible) return;
            b.Visibility = Visibility.Visible;
            System.Windows.Media.Animation.DoubleAnimation spin =
                new System.Windows.Media.Animation.DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.2));
            spin.RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever;
            rot.BeginAnimation(RotateTransform.AngleProperty, spin);
        }

        static void Broadcast(string area)
        {
            if (area == null) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { Native.BroadcastSettingChange(area); } catch { }
            });
        }

        void Refresh(string id)
        {
            Action a;
            if (!refreshers.TryGetValue(id, out a)) return;
            bool prev = loading;
            loading = true;
            try { a(); } catch { }
            loading = prev;
        }

        void RefreshAll()
        {
            bool prev = loading;
            loading = true;
            foreach (Action a in refreshers.Values)
            {
                try { a(); } catch { }
            }
            loading = prev;
            RefreshEffectControls();
            UpdatePreview();
        }

        void ShowBanner(bool show)
        {
            F<Border>("RestartBanner").Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }

        // ================================================================
        //  Aparência
        // ================================================================

        void BuildAppearance()
        {
            WrapPanel modes = F<WrapPanel>("EffectModes");
            effectButtons = new RadioButton[EffectNames.Length];
            for (int i = 0; i < EffectNames.Length; i++)
            {
                int m = i;
                RadioButton rb = new RadioButton { Style = Res<Style>("Seg"), Content = EffectNames[i], GroupName = "effmode" };
                rb.Checked += (o, e) =>
                {
                    if (loading) return;
                    eff.Mode = (EffectMode)m;
                    EffectChanged();
                };
                modes.Children.Add(rb);
                effectButtons[i] = rb;
            }

            WrapPanel sw = F<WrapPanel>("Swatches");
            foreach (string hex in SwatchColors)
            {
                string h = hex;
                Border ring = new Border
                {
                    Width = 34, Height = 34,
                    CornerRadius = new CornerRadius(17),
                    BorderThickness = new Thickness(2),
                    BorderBrush = Brushes.Transparent,
                    Margin = new Thickness(0, 0, 6, 8),
                    Cursor = Cursors.Hand,
                    Tag = h,
                    ToolTip = h,
                    Background = Brushes.Transparent,
                    Child = new Border
                    {
                        CornerRadius = new CornerRadius(13),
                        Margin = new Thickness(2),
                        Background = BrushFromHex(h),
                        BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
                        BorderThickness = new Thickness(1),
                    },
                };
                ring.MouseLeftButtonUp += (o, e) => SetColorHex(h);
                sw.Children.Add(ring);
                swatchBorders.Add(ring);
            }

            TextBox hexBox = F<TextBox>("HexBox");
            hexBox.KeyDown += (o, e) => { if (e.Key == Key.Enter) SetColorHex(hexBox.Text); };
            hexBox.LostFocus += (o, e) => SetColorHex(hexBox.Text);

            F<Button>("BtnPickColor").Click += (o, e) =>
            {
                using (WF.ColorDialog d = new WF.ColorDialog())
                {
                    d.FullOpen = true;
                    d.AnyColor = true;
                    d.Color = SD.Color.FromArgb(eff.R, eff.G, eff.B);
                    if (d.ShowDialog() == WF.DialogResult.OK)
                    {
                        eff.R = d.Color.R; eff.G = d.Color.G; eff.B = d.Color.B;
                        if (eff.Mode == EffectMode.Default || eff.Mode == EffectMode.Clear || eff.Mode == EffectMode.Blur)
                            eff.Mode = EffectMode.Color;
                        EffectChanged();
                    }
                }
            };

            Slider slider = F<Slider>("OpacitySlider");
            slider.ValueChanged += (o, e) =>
            {
                F<TextBlock>("OpacityLabel").Text = (int)Math.Round(slider.Value) + "%";
                if (loading) return;
                eff.Opacity = (int)Math.Round(slider.Value);
                EffectChanged();
            };

            CheckBox max = F<CheckBox>("MaxToggle");
            System.Windows.Automation.AutomationProperties.SetName(max, "Ao maximizar uma janela");
            System.Windows.Automation.AutomationProperties.SetName(F<TextBox>("HexBox"), "Código da cor");
            System.Windows.Automation.AutomationProperties.SetName(F<Slider>("OpacitySlider"), "Opacidade");
            RoutedEventHandler mh = (o, e) =>
            {
                if (loading) return;
                eff.MaxEnabled = max.IsChecked == true;
                EffectChanged();
            };
            max.Checked += mh;
            max.Unchecked += mh;

            WrapPanel mm = F<WrapPanel>("MaxModes");
            maxButtons = new RadioButton[MaxModeNames.Length];
            for (int i = 0; i < MaxModeNames.Length; i++)
            {
                int m = i;
                RadioButton rb = new RadioButton { Style = Res<Style>("Seg"), Content = MaxModeNames[i], GroupName = "maxmode" };
                rb.Checked += (o, e) =>
                {
                    if (loading) return;
                    eff.MaxMode = m;
                    EffectChanged();
                };
                mm.Children.Add(rb);
                maxButtons[i] = rb;
            }

            AddTweakRows(F<StackPanel>("ThemeRows"), Tweaks.All.Where(t => t.Group == "theme"), false);

            // ---------- Formato (dock) ----------
            WrapPanel shapes = F<WrapPanel>("ShapeModes");
            shapeButtons = new RadioButton[ShapeNames.Length];
            for (int i = 0; i < ShapeNames.Length; i++)
            {
                bool dockOn = i == 1;
                RadioButton rb = new RadioButton { Style = Res<Style>("Seg"), Content = ShapeNames[i], GroupName = "shape" };
                rb.Checked += (o, e) =>
                {
                    if (loading) return;
                    eff.DockOn = dockOn;
                    EffectChanged();
                    UpdateConflictWarning();
                };
                shapes.Children.Add(rb);
                shapeButtons[i] = rb;
            }

            CheckBox dt = F<CheckBox>("DockTrayToggle");
            System.Windows.Automation.AutomationProperties.SetName(dt, "Relógio e bandeja em um dock separado");
            RoutedEventHandler dth = (o, e) =>
            {
                if (loading) return;
                eff.DockTray = dt.IsChecked == true;
                EffectChanged();
            };
            dt.Checked += dth;
            dt.Unchecked += dth;

            Slider rs = F<Slider>("RadiusSlider");
            System.Windows.Automation.AutomationProperties.SetName(rs, "Arredondamento do dock");
            rs.ValueChanged += (o, e) =>
            {
                F<TextBlock>("RadiusLabel").Text = (int)Math.Round(rs.Value) + " px";
                if (loading) return;
                eff.DockRadius = (int)Math.Round(rs.Value);
                EffectChanged();
            };
        }

        void SetColorHex(string text)
        {
            byte r, g, b;
            if (!EffectSettings.TryParseHex(text, out r, out g, out b))
            {
                RefreshEffectControls();
                return;
            }
            if (r == eff.R && g == eff.G && b == eff.B) { RefreshEffectControls(); return; }
            eff.R = r; eff.G = g; eff.B = b;
            if (eff.Mode == EffectMode.Default || eff.Mode == EffectMode.Clear || eff.Mode == EffectMode.Blur)
                eff.Mode = EffectMode.Color;
            EffectChanged();
        }

        void EffectChanged()
        {
            engine.Update(eff);
            RefreshEffectControls();
            UpdatePreview();
            UpdateTrayChecks();
            UpdateEngineStatus();
            saveTimer.Stop();
            saveTimer.Start();
        }

        void RefreshEffectControls()
        {
            if (effectButtons == null) return;
            bool prev = loading;
            loading = true;
            try
            {
                for (int i = 0; i < effectButtons.Length; i++) effectButtons[i].IsChecked = (int)eff.Mode == i;
                for (int i = 0; i < maxButtons.Length; i++) maxButtons[i].IsChecked = eff.MaxMode == i;

                string hex = eff.Hex;
                foreach (Border b in swatchBorders)
                {
                    bool sel = string.Equals((string)b.Tag, hex, StringComparison.OrdinalIgnoreCase);
                    b.BorderBrush = sel ? Brushes.White : Brushes.Transparent;
                }
                F<Border>("ColorChip").Background = BrushFromHex(hex);
                TextBox hb = F<TextBox>("HexBox");
                if (!hb.IsKeyboardFocused) hb.Text = hex;

                Slider s = F<Slider>("OpacitySlider");
                s.Value = eff.Opacity;
                F<TextBlock>("OpacityLabel").Text = eff.Opacity + "%";

                bool usesOpacity = eff.Mode == EffectMode.Color || eff.Mode == EffectMode.Acrylic;
                bool usesColor = usesOpacity || (eff.MaxEnabled && eff.MaxMode == 1);
                F<Grid>("OpacityRow").IsEnabled = usesOpacity;
                F<Grid>("OpacityRow").Opacity = usesOpacity ? 1 : 0.4;
                F<Border>("ColorCard").Opacity = usesColor ? 1 : 0.6;

                F<CheckBox>("MaxToggle").IsChecked = eff.MaxEnabled;
                F<WrapPanel>("MaxModes").IsEnabled = eff.MaxEnabled;
                F<WrapPanel>("MaxModes").Opacity = eff.MaxEnabled ? 1 : 0.4;
                // No modo dock o fundo é sempre o do dock
                F<Border>("MaxCard").IsEnabled = !eff.DockOn;
                F<Border>("MaxCard").Opacity = eff.DockOn ? 0.45 : 1;
                F<Border>("MaxCard").ToolTip = eff.DockOn ? "Não se aplica no modo dock." : null;

                for (int i = 0; i < shapeButtons.Length; i++) shapeButtons[i].IsChecked = (i == 1) == eff.DockOn;
                F<CheckBox>("DockTrayToggle").IsChecked = eff.DockTray;
                F<Slider>("RadiusSlider").Value = eff.DockRadius;
                F<TextBlock>("RadiusLabel").Text = eff.DockRadius + " px";
                F<StackPanel>("DockOptions").IsEnabled = eff.DockOn;
                F<StackPanel>("DockOptions").Opacity = eff.DockOn ? 1 : 0.4;
            }
            finally { loading = prev; }
        }

        // ---------- Outros apps que também pintam a barra ----------

        static readonly string[] ConflictingApps = { "TranslucentTB", "TaskbarX", "RoundedTB" };
        string conflictName;

        void UpdateConflictWarning()
        {
            conflictName = null;
            foreach (string n in ConflictingApps)
            {
                if (Process.GetProcessesByName(n).Length > 0) { conflictName = n; break; }
            }
            Border card = F<Border>("ConflictCard");
            if (conflictName == null) { card.Visibility = Visibility.Collapsed; return; }
            card.Visibility = Visibility.Visible;
            F<TextBlock>("ConflictTitle").Text = "O " + conflictName + " também está mudando o fundo da barra";
            if (eff.DockOn && conflictName == "TranslucentTB")
                F<TextBlock>("ConflictText").Text =
                    "O modo dock convive com ele se o TranslucentTB estiver em \"Clear\" (transparente). " +
                    "Em outro estilo, o fundo da barra inteira pode reaparecer atrás do dock.";
            else F<TextBlock>("ConflictText").Text =
                "Os dois apps disputam a barra, então o visual pode piscar ou não mudar como esperado. " +
                "Enquanto o " + conflictName + " estiver aberto, \"Padrão do Windows\" não volta ao visual original. " +
                "Feche-o para usar os efeitos daqui.";
            F<Button>("BtnCloseConflict").Content = "Encerrar " + conflictName;
        }

        void CloseConflictingApp()
        {
            if (conflictName == null) return;
            string n = conflictName;
            if (MessageBox.Show(win,
                    "Encerrar o " + n + " agora?\n\nSe ele inicia junto com o Windows, ele volta na próxima vez. " +
                    "Para evitar, desative a inicialização automática nas opções do próprio " + n + ".",
                    "Encerrar " + n, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            foreach (Process p in Process.GetProcessesByName(n))
            {
                try
                {
                    p.CloseMainWindow();
                    if (!p.WaitForExit(1500)) p.Kill();
                }
                catch { }
            }
            Thread.Sleep(300);
            engine.Update(eff);
            UpdateConflictWarning();
            Toast(n + " encerrado", false);
        }

        void UpdateEngineStatus()
        {
            bool active = AccentEngine.NeedsTimer(eff);
            F<System.Windows.Shapes.Ellipse>("EngineDot").Fill = new SolidColorBrush(active ? Color.FromRgb(0x22, 0xC5, 0x5E) : Color.FromRgb(0x6B, 0x6B, 0x75));
            string label = eff.DockOn ? "Dock · " + EffectNames[(int)eff.Mode] : EffectNames[(int)eff.Mode];
            F<TextBlock>("EngineText").Text = active
                ? "Efeito ativo: " + label
                : "Visual padrão do Windows";
            if (tray != null)
                tray.Text = active ? "Taskbar Studio — " + label : "Taskbar Studio";
        }

        // ---------- Pré-visualização ----------

        void UpdatePreview()
        {
            if (win == null) return;
            Grid bar = F<Grid>("MockBar");
            Grid blur = F<Grid>("MockBlur");
            Border tint = F<Border>("MockTint");

            bool lightSys = Tweaks.Get("colormode").Current() == 0;
            bool transparencyOn = Tweaks.Get("transparency").Current() == 1;
            byte a = (byte)Math.Round(eff.Opacity * 2.55);
            Color c = Color.FromRgb(eff.R, eff.G, eff.B);
            bool darkText = false;

            switch (eff.Mode)
            {
                case EffectMode.Clear:
                    blur.Visibility = Visibility.Collapsed;
                    tint.Background = Brushes.Transparent;
                    break;
                case EffectMode.Color:
                    blur.Visibility = Visibility.Collapsed;
                    tint.Background = new SolidColorBrush(Color.FromArgb(a, c.R, c.G, c.B));
                    darkText = a > 150 && Luma(c) > 0.62;
                    break;
                case EffectMode.Acrylic:
                    blur.Visibility = Visibility.Visible;
                    tint.Background = new SolidColorBrush(Color.FromArgb(a, c.R, c.G, c.B));
                    darkText = a > 150 && Luma(c) > 0.62;
                    break;
                case EffectMode.Blur:
                    blur.Visibility = Visibility.Visible;
                    tint.Background = new SolidColorBrush(Color.FromArgb(0x10, 0, 0, 0));
                    break;
                default:
                    blur.Visibility = transparencyOn ? Visibility.Visible : Visibility.Collapsed;
                    byte da = transparencyOn ? (byte)0xC8 : (byte)0xFF;
                    tint.Background = new SolidColorBrush(lightSys ? Color.FromArgb(da, 0xEE, 0xEE, 0xF0) : Color.FromArgb(da, 0x1C, 0x1C, 0x1E));
                    darkText = lightSys;
                    break;
            }

            Border iconsHost = F<Border>("MockIconsHost");
            Border trayHost = F<Border>("MockTrayHost");
            if (eff.DockOn)
            {
                // Barra transparente; o fundo vai só atrás dos ícones e do relógio
                Color pf, ps; bool pshadow;
                DockEngine.ComputeLook(eff, lightSys, out pf, out ps, out pshadow);
                blur.Visibility = Visibility.Collapsed;
                tint.Background = Brushes.Transparent;
                F<Border>("MockTopLine").Visibility = Visibility.Collapsed;
                darkText = pf.A > 150 && Luma(pf) > 0.62;
                foreach (Border host in new[] { iconsHost, trayHost })
                {
                    host.Background = new SolidColorBrush(pf);
                    host.BorderBrush = new SolidColorBrush(ps);
                    host.BorderThickness = new Thickness(1);
                    host.CornerRadius = new CornerRadius(Math.Min(eff.DockRadius, 19));
                    host.Height = 38;
                    host.Effect = pshadow ? new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 10, ShadowDepth = 1, Direction = 270, Opacity = 0.35 } : null;
                }
                iconsHost.Padding = new Thickness(4, 0, 4, 0);
                trayHost.Padding = new Thickness(10, 0, 4, 0);
                trayHost.Visibility = eff.DockTray ? Visibility.Visible : Visibility.Collapsed;
            }
            else
            {
                F<Border>("MockTopLine").Visibility = Visibility.Visible;
                foreach (Border host in new[] { iconsHost, trayHost })
                {
                    host.Background = Brushes.Transparent;
                    host.BorderThickness = new Thickness(0);
                    host.Height = double.NaN;
                    host.Effect = null;
                }
                iconsHost.Padding = new Thickness(0);
                trayHost.Padding = new Thickness(6, 0, 6, 0);
                trayHost.Visibility = Visibility.Visible;
            }

            Brush fg = darkText ? new SolidColorBrush(Color.FromRgb(0x1A, 0x1A, 0x1A)) : Brushes.White;
            TextElement.SetForeground(bar, fg);

            bar.VerticalAlignment = Tweaks.Get("position").Current() == 1 ? VerticalAlignment.Top : VerticalAlignment.Bottom;

            int align = Tweaks.Get("align").Current();
            StackPanel icons = F<StackPanel>("MockIcons");
            iconsHost.HorizontalAlignment = align == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Center;
            iconsHost.Margin = align == 0 ? new Thickness(eff.DockOn ? 6 : 10, 0, 0, 0) : new Thickness(0);

            F<StackPanel>("MockWidgets").Visibility =
                (Tweaks.Get("widgets").Current() == 1 && align == 1) ? Visibility.Visible : Visibility.Collapsed;

            BuildMockIcons(icons, fg, darkText);
            UpdateClock();
        }

        static double Luma(Color c)
        {
            return (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;
        }

        void BuildMockIcons(StackPanel icons, Brush fg, bool darkText)
        {
            icons.Children.Clear();
            icons.Children.Add(StartLogo());

            Color pillColor = darkText ? Color.FromArgb(0x18, 0, 0, 0) : Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF);
            int search = Tweaks.Get("search").Current();
            if (search == 1)
            {
                icons.Children.Add(MockGlyph("\uE721", 15));
            }
            else if (search == 2 || search == 3)
            {
                StackPanel inner = new StackPanel { Orientation = Orientation.Horizontal };
                inner.Children.Add(new TextBlock { Text = "\uE721", Style = Res<Style>("Glyph"), FontSize = 12 });
                inner.Children.Add(new TextBlock { Text = "Pesquisar", FontSize = 11, Margin = new Thickness(8, 0, 0, 0), Opacity = 0.85, VerticalAlignment = VerticalAlignment.Center });
                icons.Children.Add(new Border
                {
                    Height = 28,
                    Width = search == 3 ? 150 : 96,
                    CornerRadius = new CornerRadius(14),
                    Background = new SolidColorBrush(pillColor),
                    Padding = new Thickness(12, 0, 12, 0),
                    Margin = new Thickness(6, 0, 6, 0),
                    Child = inner,
                });
            }
            if (Tweaks.Get("taskview").Current() == 1) icons.Children.Add(MockGlyph("\uE7C4", 15));

            string[] apps = { "#F59E0B", "#3B82F6", "#22C55E", "#EF4444", "#A855F7", "#0EA5E9" };
            bool labels = Tweaks.Get("glom").Current() == 2;
            string[] names = { "Arquivos", "Navegador", "Planilha", "Música", "Editor", "Chat" };
            for (int i = 0; i < apps.Length; i++)
            {
                Border sq = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(6), Background = BrushFromHex(apps[i]) };
                if (labels && i < 3)
                {
                    StackPanel sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(5, 0, 5, 0) };
                    sp.Children.Add(sq);
                    sp.Children.Add(new TextBlock { Text = names[i], FontSize = 11, Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
                    icons.Children.Add(new Border { Background = new SolidColorBrush(pillColor), CornerRadius = new CornerRadius(5), Padding = new Thickness(4, 4, 8, 4), Margin = new Thickness(2, 0, 2, 0), Child = sp });
                }
                else
                {
                    sq.Margin = new Thickness(7, 0, 7, 0);
                    icons.Children.Add(sq);
                }
            }
        }

        FrameworkElement StartLogo()
        {
            Grid g = new Grid { Width = 20, Height = 20, Margin = new Thickness(8, 0, 8, 0) };
            LinearGradientBrush br = new LinearGradientBrush(Color.FromRgb(0x4C, 0xC2, 0xFF), Color.FromRgb(0x00, 0x67, 0xC0), 45);
            for (int i = 0; i < 4; i++)
            {
                Border b = new Border
                {
                    Width = 9, Height = 9,
                    CornerRadius = new CornerRadius(1.5),
                    Background = br,
                    HorizontalAlignment = i % 2 == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                    VerticalAlignment = i < 2 ? VerticalAlignment.Top : VerticalAlignment.Bottom,
                };
                g.Children.Add(b);
            }
            return g;
        }

        TextBlock MockGlyph(string glyph, double size)
        {
            return new TextBlock { Text = glyph, Style = Res<Style>("Glyph"), FontSize = size, Margin = new Thickness(9, 0, 9, 0) };
        }

        void UpdateClock()
        {
            if (win == null || !win.IsVisible) return;
            bool secs = Tweaks.Get("seconds").Current() == 1;
            DateTime now = DateTime.Now;
            F<TextBlock>("MockClock").Text = now.ToString(secs ? "HH:mm:ss" : "HH:mm");
            F<TextBlock>("MockDate").Text = now.ToString("dd/MM/yyyy");
        }

        static SolidColorBrush BrushFromHex(string hex)
        {
            byte r, g, b;
            EffectSettings.TryParseHex(hex, out r, out g, out b);
            return new SolidColorBrush(Color.FromRgb(r, g, b));
        }

        // ================================================================
        //  Perfis, estilos prontos e backup
        // ================================================================

        Dictionary<string, string> CaptureProfile()
        {
            Dictionary<string, string> d = new Dictionary<string, string>();
            foreach (Tweak t in Tweaks.All) d[t.Id] = t.Current().ToString();
            eff.Write(d);
            return d;
        }

        void ApplyProfile(Dictionary<string, string> p, string label)
        {
            if (bridgeBusy) { Toast("Aguarde terminar a operação atual e tente de novo.", true); return; }

            List<string> blocked = new List<string>();
            List<KeyValuePair<Tweak, int>> viaSettings = new List<KeyValuePair<Tweak, int>>();
            foreach (Tweak t in Tweaks.All)
            {
                string s; int v;
                if (!p.TryGetValue(t.Id, out s) || !int.TryParse(s, out v)) continue;
                if (v < 0 || v >= t.Labels.Length || t.Unavailable) continue;
                if (t.ViaSettings)
                {
                    // Sempre envia (o valor guardado pode estar desatualizado); o Configurações ignora o que já está igual.
                    viaSettings.Add(new KeyValuePair<Tweak, int>(t, v));
                    pending.Remove(t.Id);
                    continue;
                }
                if (t.Current() == v) continue;
                try
                {
                    if (t.Setter != null) t.Setter(v); else t.WriteRegistry(v);
                    Broadcast(t.Broadcast);
                }
                catch { blocked.Add(t.Title); }
            }
            eff.Read(p);
            engine.Update(eff);
            RefreshAll();
            UpdateTrayChecks();
            UpdateEngineStatus();
            UpdateConflictWarning();
            SaveConfig();

            if (viaSettings.Count == 0)
            {
                if (blocked.Count > 0) Toast(label + " aplicado. Não deu para mudar: " + string.Join(", ", blocked) + ".", true);
                else Toast(label + " aplicado", false);
                return;
            }
            foreach (KeyValuePair<Tweak, int> kv in viaSettings) Tweaks.Cache[kv.Key.Id] = kv.Value;
            UpdatePreview();
            ApplyViaSettings(viaSettings, failed =>
            {
                blocked.AddRange(failed);
                if (blocked.Count > 0) Toast(label + " aplicado. Não deu para mudar: " + string.Join(", ", blocked) + ".", true);
                else Toast(label + " aplicado", false);
            });
        }

        void EnsureBackup()
        {
            if (File.Exists(Store.BackupPath)) return;
            try
            {
                Dictionary<string, string> d = CaptureProfile();
                d["name"] = "Configuração original";
                Store.WriteIni(Store.BackupPath, d, "Configuração da barra antes do Taskbar Studio");
            }
            catch (Exception ex) { Store.Log(ex); }
        }

        void BuildProfiles()
        {
            WrapPanel host = F<WrapPanel>("PresetPanel");
            foreach (Preset p in Preset.All)
            {
                Preset pp = p;
                Button btn = new Button { Style = Res<Style>("Tile"), Content = PresetTile(pp) };
                System.Windows.Automation.AutomationProperties.SetName(btn, "Estilo " + pp.Name);
                btn.Click += (o, e) => ApplyProfile(pp.Values, "Estilo \"" + pp.Name + "\"");
                host.Children.Add(btn);
            }

            TextBox name = F<TextBox>("ProfileName");
            TextBlock hint = F<TextBlock>("ProfileHint");
            name.TextChanged += (o, e) => hint.Visibility = name.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            name.KeyDown += (o, e) => { if (e.Key == Key.Enter) SaveProfile(); };
            F<Button>("BtnSaveProfile").Click += (o, e) => SaveProfile();

            F<Button>("BtnImport").Click += (o, e) =>
            {
                Microsoft.Win32.OpenFileDialog dlg = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "Importar perfil",
                    Filter = "Perfil do Taskbar Studio (*.ini)|*.ini|Todos os arquivos (*.*)|*.*",
                };
                if (dlg.ShowDialog(win) != true) return;
                try
                {
                    Dictionary<string, string> d = Store.ReadIni(dlg.FileName);
                    if (!d.Keys.Any(k => Tweaks.Get(k) != null || k.StartsWith("effect.")))
                    {
                        Toast("Esse arquivo não parece um perfil do Taskbar Studio.", true);
                        return;
                    }
                    string n;
                    if (!d.TryGetValue("name", out n) || n.Length == 0) n = Path.GetFileNameWithoutExtension(dlg.FileName);
                    d["name"] = n;
                    Store.WriteIni(UniqueProfilePath(n), d, "Perfil do Taskbar Studio");
                    RebuildProfileList();
                    Toast("Perfil \"" + n + "\" importado", false);
                }
                catch (Exception ex) { Toast("Não foi possível importar: " + ex.Message, true); }
            };

            RebuildProfileList();
            RebuildBackupRow();
        }

        static string UniqueProfilePath(string name)
        {
            string baseName = Store.SafeFileName(name);
            string path = Path.Combine(Store.ProfilesDir, baseName + ".ini");
            int i = 2;
            while (File.Exists(path)) path = Path.Combine(Store.ProfilesDir, baseName + " (" + (i++) + ").ini");
            return path;
        }

        void SaveProfile()
        {
            TextBox box = F<TextBox>("ProfileName");
            string name = box.Text.Trim();
            if (name.Length == 0) { Toast("Dê um nome ao perfil antes de salvar.", true); box.Focus(); return; }
            Dictionary<string, string> d = CaptureProfile();
            d["name"] = name;
            string path = Path.Combine(Store.ProfilesDir, Store.SafeFileName(name) + ".ini");
            bool existed = File.Exists(path);
            try
            {
                Store.WriteIni(path, d, "Perfil do Taskbar Studio");
                box.Text = "";
                RebuildProfileList();
                Toast(existed ? "Perfil \"" + name + "\" atualizado" : "Perfil \"" + name + "\" salvo", false);
            }
            catch (Exception ex) { Toast("Não foi possível salvar: " + ex.Message, true); }
        }

        void RebuildProfileList()
        {
            StackPanel host = F<StackPanel>("ProfileList");
            host.Children.Clear();
            List<KeyValuePair<string, string>> list = Store.ListProfiles();
            F<TextBlock>("NoProfiles").Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            foreach (KeyValuePair<string, string> kv in list)
            {
                string name = kv.Key, path = kv.Value;
                StackPanel actions = new StackPanel { Orientation = Orientation.Horizontal };

                Button apply = new Button { Style = Res<Style>("BtnPrimary"), Content = "Aplicar" };
                apply.Click += (o, e) => ApplyProfile(Store.ReadIni(path), "Perfil \"" + name + "\"");

                Button export = new Button { Style = Res<Style>("Btn"), Content = "Exportar…", Margin = new Thickness(8, 0, 0, 0) };
                export.Click += (o, e) =>
                {
                    Microsoft.Win32.SaveFileDialog dlg = new Microsoft.Win32.SaveFileDialog
                    {
                        Title = "Exportar perfil",
                        FileName = Path.GetFileName(path),
                        Filter = "Perfil do Taskbar Studio (*.ini)|*.ini",
                    };
                    if (dlg.ShowDialog(win) != true) return;
                    try { File.Copy(path, dlg.FileName, true); Toast("Perfil exportado", false); }
                    catch (Exception ex) { Toast("Não foi possível exportar: " + ex.Message, true); }
                };

                Button del = new Button
                {
                    Style = Res<Style>("Btn"),
                    Margin = new Thickness(8, 0, 0, 0),
                    ToolTip = "Excluir perfil",
                    Content = new TextBlock { Text = "\uE74D", Style = Res<Style>("Glyph"), FontSize = 14 },
                };
                System.Windows.Automation.AutomationProperties.SetName(del, "Excluir perfil " + name);
                del.Click += (o, e) =>
                {
                    if (MessageBox.Show(win, "Excluir o perfil \"" + name + "\"?", "Excluir perfil",
                            MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                    try { File.Delete(path); RebuildProfileList(); Toast("Perfil excluído", false); }
                    catch (Exception ex) { Toast("Não foi possível excluir: " + ex.Message, true); }
                };

                actions.Children.Add(apply);
                actions.Children.Add(export);
                actions.Children.Add(del);
                host.Children.Add(Row("\uE77B", name, "Salvo em " + File.GetLastWriteTime(path).ToString("dd/MM/yyyy 'às' HH:mm"),
                    actions, false, false));
            }
        }

        void RebuildBackupRow()
        {
            StackPanel host = F<StackPanel>("BackupRows");
            host.Children.Clear();
            Button restore = new Button { Style = Res<Style>("Btn"), Content = "Restaurar" };
            restore.Click += (o, e) =>
            {
                if (!File.Exists(Store.BackupPath)) { Toast("Backup não encontrado.", true); return; }
                if (MessageBox.Show(win, "Voltar a barra de tarefas para como ela estava antes de você usar o Taskbar Studio?",
                        "Restaurar configuração original", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                ApplyProfile(Store.ReadIni(Store.BackupPath), "Configuração original");
            };
            string when = File.Exists(Store.BackupPath)
                ? "Backup feito em " + File.GetLastWriteTime(Store.BackupPath).ToString("dd/MM/yyyy 'às' HH:mm") + ", na primeira leitura das configurações do Windows."
                : "O backup é criado automaticamente na primeira vez que o app lê as configurações do Windows (ao abrir Layout ou Itens da barra).";
            restore.IsEnabled = File.Exists(Store.BackupPath);
            host.Children.Add(Row("\uE81C", "Restaurar a configuração original", when, restore, false, false));
        }

        FrameworkElement PresetTile(Preset p)
        {
            StackPanel sp = new StackPanel();
            Grid mini = new Grid { Height = 54 };
            mini.Clip = new RectangleGeometry(new Rect(0, 0, 206, 54), 6, 6);
            LinearGradientBrush wall = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1),
            };
            wall.GradientStops.Add(new GradientStop(Color.FromRgb(0x0E, 0x24, 0x66), 0));
            wall.GradientStops.Add(new GradientStop(Color.FromRgb(0x2F, 0x55, 0xD4), 0.45));
            wall.GradientStops.Add(new GradientStop(Color.FromRgb(0x8E, 0x44, 0xD8), 0.8));
            wall.GradientStops.Add(new GradientStop(Color.FromRgb(0xF0, 0x6C, 0xB0), 1));
            mini.Background = wall;

            Color bc = ParseArgb(p.BarColor);
            Border barBg = new Border { Height = 16, VerticalAlignment = VerticalAlignment.Bottom, Background = new SolidColorBrush(bc) };
            mini.Children.Add(barBg);

            string a;
            bool left = p.Values.TryGetValue("align", out a) && a == "0";
            StackPanel dots = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Bottom,
                HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Center,
                Margin = new Thickness(left ? 8 : 0, 0, 0, 4),
            };
            string[] cols = { "#4CC2FF", "#F59E0B", "#22C55E", "#EF4444", "#A855F7" };
            foreach (string cc in cols)
                dots.Children.Add(new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(2), Background = BrushFromHex(cc), Margin = new Thickness(2, 0, 2, 0) });

            string dk;
            if (p.Values.TryGetValue("dock.on", out dk) && dk == "1")
            {
                // Miniatura do dock: fundo arredondado só atrás dos ícones
                dots.Margin = new Thickness(0);
                dots.VerticalAlignment = VerticalAlignment.Center;
                dots.HorizontalAlignment = HorizontalAlignment.Center;
                mini.Children.Add(new Border
                {
                    Height = 14,
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(4, 0, 4, 0),
                    Margin = new Thickness(0, 0, 0, 3),
                    VerticalAlignment = VerticalAlignment.Bottom,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Background = new SolidColorBrush(Color.FromArgb(0xC0, 0x1C, 0x1C, 0x1E)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
                    BorderThickness = new Thickness(0.5),
                    Child = dots,
                });
            }
            else mini.Children.Add(dots);

            sp.Children.Add(mini);
            sp.Children.Add(new TextBlock { Text = p.Name, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 12, 0, 0) });
            sp.Children.Add(new TextBlock { Text = p.Desc, Style = Res<Style>("RowDesc"), Margin = new Thickness(2, 3, 0, 2), Height = 34 });
            return sp;
        }

        static Color ParseArgb(string hex)
        {
            string s = hex.TrimStart('#');
            uint v = Convert.ToUInt32(s, 16);
            if (s.Length == 6) v |= 0xFF000000;
            return Color.FromArgb((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
        }

        // ================================================================
        //  Configurações do app
        // ================================================================

        void BuildSettings()
        {
            StackPanel host = F<StackPanel>("AppRows");

            CheckBox startup = new CheckBox { Style = Res<Style>("Switch") };
            System.Windows.Automation.AutomationProperties.SetName(startup, "Iniciar com o Windows");
            startup.IsChecked = Store.GetStartup();
            RoutedEventHandler sh = (o, e) =>
            {
                try
                {
                    Store.SetStartup(startup.IsChecked == true);
                    Toast(startup.IsChecked == true ? "Vai iniciar junto com o Windows" : "Não vai mais iniciar com o Windows", false);
                }
                catch (Exception ex) { Toast("Não foi possível alterar: " + ex.Message, true); }
            };
            startup.Checked += sh;
            startup.Unchecked += sh;
            refreshers["__startup"] = () => startup.IsChecked = Store.GetStartup();
            host.Children.Add(Row("\uE7E8", "Iniciar com o Windows",
                "Abre minimizado na bandeja ao ligar o computador, para o efeito da barra já estar ativo.", startup, false, false));

            CheckBox trayCb = new CheckBox { Style = Res<Style>("Switch"), IsChecked = minimizeToTray };
            System.Windows.Automation.AutomationProperties.SetName(trayCb, "Minimizar para a bandeja ao fechar");
            RoutedEventHandler th = (o, e) =>
            {
                minimizeToTray = trayCb.IsChecked == true;
                SaveConfig();
            };
            trayCb.Checked += th;
            trayCb.Unchecked += th;
            host.Children.Add(Row("\uE8A7", "Minimizar para a bandeja ao fechar",
                "Fechar a janela mantém o app rodando perto do relógio. Desativado, fechar encerra o app e a barra volta ao visual padrão.",
                trayCb, false, false));

            StackPanel tools = F<StackPanel>("ToolRows");
            Button restart = new Button { Style = Res<Style>("Btn"), Content = "Reiniciar" };
            restart.Click += (o, e) => RestartExplorer();
            tools.Children.Add(Row("\uE72C", "Reiniciar o Explorer",
                "Recarrega a barra para aplicar mudanças que exigem reinício. Janelas abertas do Explorador de Arquivos serão fechadas.",
                restart, false, false));

            Button winSettings = new Button { Style = Res<Style>("Btn"), Content = "Abrir" };
            winSettings.Click += (o, e) => { try { Process.Start("ms-settings:taskbar"); } catch { } };
            tools.Children.Add(Row("\uE713", "Configurações da barra no Windows",
                "Abre a página oficial do Windows, para itens que só podem ser mudados por lá.", winSettings, false, false));

            Button folder = new Button { Style = Res<Style>("Btn"), Content = "Abrir pasta" };
            folder.Click += (o, e) => { try { Process.Start("explorer.exe", "\"" + Store.Dir + "\""); } catch { } };
            tools.Children.Add(Row("\uE8B7", "Pasta de dados", Store.Dir, folder, false, false));
        }

        void SaveConfig()
        {
            eff.Write(cfg);
            cfg["app.tray"] = minimizeToTray ? "1" : "0";
            foreach (KeyValuePair<string, int> kv in Tweaks.Cache)
                cfg["win." + kv.Key] = kv.Value.ToString();
            try { Store.WriteIni(Store.ConfigPath, cfg, "Configuração do Taskbar Studio"); }
            catch (Exception ex) { Store.Log(ex); }
        }

        // ================================================================
        //  Explorer
        // ================================================================

        void RestartExplorer()
        {
            string msg = "O Explorer será reiniciado: a barra de tarefas some por alguns segundos e as janelas abertas do Explorador de Arquivos serão fechadas.\n\nContinuar?";
            MessageBoxResult r = win.IsVisible
                ? MessageBox.Show(win, msg, "Reiniciar Explorer", MessageBoxButton.OKCancel, MessageBoxImage.Question)
                : MessageBox.Show(msg, "Reiniciar Explorer", MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (r != MessageBoxResult.OK) return;

            ShowBanner(false);
            Toast("Reiniciando o Explorer…", false);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    foreach (Process p in Process.GetProcessesByName("explorer"))
                    {
                        try { p.Kill(); p.WaitForExit(5000); } catch { }
                    }
                    Thread.Sleep(2500);
                    if (Process.GetProcessesByName("explorer").Length == 0)
                        Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"));
                }
                catch (Exception ex) { Store.Log(ex); }
                Thread.Sleep(1500);
                app.Dispatcher.BeginInvoke(new Action(() =>
                {
                    engine.Update(eff);
                    Toast("Explorer reiniciado", false);
                }));
            });
        }

        // ================================================================
        //  Bandeja
        // ================================================================

        void BuildTray()
        {
            tray = new WF.NotifyIcon();
            try
            {
                using (Stream s = IconStream()) tray.Icon = new SD.Icon(s, WF.SystemInformation.SmallIconSize);
            }
            catch { tray.Icon = SD.SystemIcons.Application; }
            tray.Text = "Taskbar Studio";

            WF.ContextMenuStrip menu = new WF.ContextMenuStrip();
            WF.ToolStripMenuItem open = new WF.ToolStripMenuItem("Abrir o Taskbar Studio");
            open.Font = new SD.Font(open.Font, SD.FontStyle.Bold);
            open.Click += (o, e) => ShowWindow();
            menu.Items.Add(open);
            menu.Items.Add(new WF.ToolStripSeparator());

            WF.ToolStripMenuItem effMenu = new WF.ToolStripMenuItem("Efeito da barra");
            trayEffectItems = new WF.ToolStripMenuItem[EffectNames.Length];
            for (int i = 0; i < EffectNames.Length; i++)
            {
                int m = i;
                WF.ToolStripMenuItem it = new WF.ToolStripMenuItem(EffectNames[i]);
                it.Click += (o, e) => { eff.Mode = (EffectMode)m; EffectChanged(); };
                effMenu.DropDownItems.Add(it);
                trayEffectItems[i] = it;
            }
            menu.Items.Add(effMenu);

            trayDockItem = new WF.ToolStripMenuItem("Modo dock (estilo Mac)");
            trayDockItem.Click += (o, e) => { eff.DockOn = !eff.DockOn; EffectChanged(); };
            menu.Items.Add(trayDockItem);

            WF.ToolStripMenuItem presets = new WF.ToolStripMenuItem("Estilos prontos");
            foreach (Preset p in Preset.All)
            {
                Preset pp = p;
                WF.ToolStripMenuItem it = new WF.ToolStripMenuItem(p.Name);
                it.Click += (o, e) => ApplyProfile(pp.Values, "Estilo \"" + pp.Name + "\"");
                presets.DropDownItems.Add(it);
            }
            menu.Items.Add(presets);

            WF.ToolStripMenuItem restart = new WF.ToolStripMenuItem("Reiniciar o Explorer");
            restart.Click += (o, e) => RestartExplorer();
            menu.Items.Add(restart);
            menu.Items.Add(new WF.ToolStripSeparator());

            WF.ToolStripMenuItem exit = new WF.ToolStripMenuItem("Sair");
            exit.Click += (o, e) => Exit();
            menu.Items.Add(exit);

            tray.ContextMenuStrip = menu;
            tray.MouseClick += (o, e) => { if (e.Button == WF.MouseButtons.Left) ShowWindow(); };
            tray.BalloonTipClicked += (o, e) => ShowWindow();
            tray.Visible = true;
            UpdateTrayChecks();
        }

        void UpdateTrayChecks()
        {
            if (trayEffectItems == null) return;
            for (int i = 0; i < trayEffectItems.Length; i++) trayEffectItems[i].Checked = (int)eff.Mode == i;
            if (trayDockItem != null) trayDockItem.Checked = eff.DockOn;
        }

        // ================================================================
        //  Notificação rápida
        // ================================================================

        void Toast(string msg, bool warning)
        {
            Border t = F<Border>("Toast");
            F<TextBlock>("ToastText").Text = msg;
            TextBlock icon = F<TextBlock>("ToastIcon");
            icon.Text = warning ? "\uE7BA" : "\uE73E";
            icon.Foreground = new SolidColorBrush(warning ? Color.FromRgb(0xFB, 0xBF, 0x24) : Color.FromRgb(0x22, 0xC5, 0x5E));
            t.Visibility = Visibility.Visible;
            if (toastTimer == null)
            {
                toastTimer = new DispatcherTimer();
                toastTimer.Tick += (o, e) => { toastTimer.Stop(); t.Visibility = Visibility.Collapsed; };
            }
            toastTimer.Interval = TimeSpan.FromSeconds(warning ? 5 : 2.5);
            toastTimer.Stop();
            toastTimer.Start();
        }
    }
}
