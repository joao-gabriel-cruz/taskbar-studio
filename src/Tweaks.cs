using System;
using System.Collections.Generic;
using Microsoft.Win32;

namespace TaskbarStudio
{
    public enum TweakKind { Toggle, Choice }

    /// <summary>
    /// Uma opção da barra de tarefas. O valor é sempre o índice da opção em <see cref="Labels"/>
    /// (para interruptores: 0 = desativado, 1 = ativado).
    ///
    /// Nas versões atuais do Windows 11 as opções da barra são gerenciadas pelo app Configurações,
    /// e os valores antigos do registro deixaram de ser lidos. Por isso cada opção é aplicada pelo
    /// próprio app Configurações (via automação de interface, <see cref="SettingsBridge"/>), com o
    /// registro como alternativa para versões antigas do Windows.
    /// </summary>
    public class Tweak
    {
        public string Id, Group, Section, Title, Description, Icon;
        public TweakKind Kind;
        public string[] Labels;
        public int Default;
        public bool NeedsRestart;

        // Pelo app Configurações do Windows
        public string SettingsPage, SettingsId;

        // Alternativa pelo registro (HKCU)
        public string RegPath, RegName, Broadcast = "TraySettings";
        public int[] RegValues;

        // Implementação própria (ex.: ocultar automaticamente)
        public Func<int?> Getter;
        public Action<int> Setter;
        public Func<int?> FallbackGetter;

        /// <summary>Desativada no Windows (ex.: opções de vários monitores com um monitor só).</summary>
        public bool Unavailable;

        public bool ViaSettings { get { return SettingsId != null && Setter == null; } }

        public int Current()
        {
            try
            {
                if (Getter != null)
                {
                    int? g = Getter();
                    if (g.HasValue) return g.Value;
                }
                int c;
                if (Tweaks.Cache.TryGetValue(Id, out c)) return c;
                int? r = ReadRegistry();
                if (r.HasValue) return r.Value;
                if (FallbackGetter != null)
                {
                    int? f = FallbackGetter();
                    if (f.HasValue) return f.Value;
                }
            }
            catch { }
            return Default;
        }

        public int? ReadRegistry()
        {
            if (RegPath == null) return null;
            int? raw = Reg.Read(RegPath, RegName);
            if (!raw.HasValue) return null;
            int idx = Array.IndexOf(RegValues, raw.Value);
            return idx >= 0 ? idx : (int?)null;
        }

        public bool WriteRegistry(int index)
        {
            if (RegPath == null || index < 0 || index >= RegValues.Length) return false;
            Reg.Write(RegPath, RegName, RegValues[index]);
            return true;
        }
    }

    public static class Reg
    {
        public static int? Read(string path, string name)
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(path))
            {
                if (k == null) return null;
                object o = k.GetValue(name);
                if (o is int) return (int)o;
                return null;
            }
        }

        public static void Write(string path, string name, int value)
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(path))
            {
                k.SetValue(name, value, RegistryValueKind.DWord);
            }
        }
    }

    public static class Tweaks
    {
        const string Adv = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
        const string SearchKey = @"Software\Microsoft\Windows\CurrentVersion\Search";
        const string Personalize = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        const string Dwm = @"Software\Microsoft\Windows\DWM";

        public const string PageTaskbar = "ms-settings:taskbar";
        public const string PageDateTime = "ms-settings:dateandtime";
        public const string PageDevelopers = "ms-settings:developers";
        public const string PageColors = "ms-settings:colors";

        /// <summary>Últimos valores lidos do (ou aplicados no) app Configurações.</summary>
        public static readonly Dictionary<string, int> Cache = new Dictionary<string, int>();

        public static readonly List<Tweak> All = new List<Tweak>();
        static readonly Dictionary<string, Tweak> byId = new Dictionary<string, Tweak>();

        public static Tweak Get(string id)
        {
            Tweak t;
            return byId.TryGetValue(id, out t) ? t : null;
        }

        static readonly string[] OnOff = { "Desativado", "Ativado" };
        static readonly int[] ZeroOne = { 0, 1 };
        static readonly string[] Glom = { "Sempre", "Quando a barra estiver cheia", "Nunca" };
        static readonly int[] Glom012 = { 0, 1, 2 };

        static Tweak Make(string id, string group, string section, string icon, string title, string desc,
                          TweakKind kind, string[] labels, int def, string page, string settingsId)
        {
            Tweak t = new Tweak();
            t.Id = id; t.Group = group; t.Section = section; t.Icon = icon; t.Title = title; t.Description = desc;
            t.Kind = kind; t.Labels = labels; t.Default = def;
            t.SettingsPage = page; t.SettingsId = settingsId;
            All.Add(t);
            byId[id] = t;
            return t;
        }

        static Tweak Toggle(string id, string group, string section, string icon, string title, string desc,
                            int def, string page, string settingsId)
        {
            return Make(id, group, section, icon, title, desc, TweakKind.Toggle, OnOff, def, page, settingsId);
        }

        static Tweak Choice(string id, string group, string section, string icon, string title, string desc,
                            string[] labels, int def, string page, string settingsId)
        {
            return Make(id, group, section, icon, title, desc, TweakKind.Choice, labels, def, page, settingsId);
        }

        static Tweak R(Tweak t, string path, string name, int[] values)
        {
            t.RegPath = path; t.RegName = name; t.RegValues = values;
            return t;
        }

        static Tweaks()
        {
            // ---------- Layout ----------
            const string L = "layout";
            R(Choice("align", L, "Posição e tamanho", "\uE8E3", "Alinhamento dos ícones",
                "Posição do botão Iniciar e dos apps na barra.",
                new[] { "Esquerda", "Centro" }, 1, PageTaskbar, "SystemSettings_DesktopTaskbar_Al_ComboBox"),
                Adv, "TaskbarAl", ZeroOne);

            Choice("position", L, "Posição e tamanho", "\uE8A0", "Posição da barra",
                "Em qual borda da tela a barra fica. Algumas opções só funcionam com a barra embaixo.",
                new[] { "Embaixo", "Em cima", "Esquerda", "Direita" }, 0, PageTaskbar, "LocationGridView");

            Tweak ah = Toggle("autohide", L, "Posição e tamanho", "\uE890", "Ocultar automaticamente",
                "A barra some e reaparece quando o mouse encosta na borda da tela.", 0, null, null);
            ah.Getter = () => Native.GetAutoHide() ? 1 : 0;
            ah.Setter = v => Native.SetAutoHide(v == 1);
            ah.Broadcast = null;

            Choice("size", L, "Posição e tamanho", "\uE740", "Tamanho da barra",
                "Altura da barra de tarefas.",
                new[] { "Padrão", "Pequena" }, 0, PageTaskbar, "SystemSettings_DesktopTaskbar_TaskbarSize_ComboBox");

            Choice("iconsize", L, "Posição e tamanho", "\uE73F", "Botões menores",
                "Quando usar ícones compactos para caber mais apps na barra.",
                new[] { "Sempre", "Quando a barra estiver cheia", "Nunca" }, 1, PageTaskbar,
                "SystemSettings_DesktopTaskbar_IconSizePreference_ComboBox");

            R(Choice("glom", L, "Agrupamento", "\uE8A9", "Combinar botões e ocultar rótulos",
                "Agrupa as janelas do mesmo app num único botão, sem o nome ao lado.",
                Glom, 0, PageTaskbar, "SystemSettings_DesktopTaskbar_GroupingMode_ComboBox"),
                Adv, "TaskbarGlomLevel", Glom012);

            R(Toggle("mm", L, "Vários monitores", "\uE7F4", "Mostrar a barra em todos os monitores",
                "Exibe uma barra de tarefas em cada tela conectada.",
                1, PageTaskbar, "SystemSettings_Taskbar_MultiMon_CheckBox"),
                Adv, "MMTaskbarEnabled", ZeroOne);

            R(Choice("mmmode", L, "Vários monitores", "\uE7F4", "Onde mostrar os apps abertos",
                "Com vários monitores, em qual barra cada janela aparece.",
                new[] { "Em todas as barras", "Barra principal e onde a janela está", "Só onde a janela está" },
                0, PageTaskbar, "SystemSettings_Taskbar_MultiMonTaskbarMode_ComboBox"),
                Adv, "MMTaskbarMode", Glom012);

            R(Choice("mmglom", L, "Vários monitores", "\uE8A9", "Combinar botões nas outras barras",
                "Agrupamento usado nas barras dos monitores secundários.",
                Glom, 0, PageTaskbar, "SystemSettings_DesktopTaskbar_SecondaryMonitorsGroupingMode_ComboBox"),
                Adv, "MMTaskbarGlomLevel", Glom012);

            // ---------- Itens ----------
            const string I = "items";
            R(Choice("search", I, "Botões da barra", "\uE721", "Pesquisa",
                "Como o botão de pesquisa aparece na barra.",
                new[] { "Oculta", "Só ícone", "Ícone e rótulo", "Caixa de pesquisa" }, 3,
                PageTaskbar, "SystemSettings_DesktopTaskbar_Search_ComboBox"),
                SearchKey, "SearchboxTaskbarMode", new[] { 0, 1, 3, 2 });

            R(Toggle("taskview", I, "Botões da barra", "\uE7C4", "Visão de Tarefas",
                "Botão para ver todas as janelas e áreas de trabalho virtuais.",
                1, PageTaskbar, "SystemSettings_DesktopTaskbar_TaskView_ToggleSwitch"),
                Adv, "ShowTaskViewButton", ZeroOne);

            R(Toggle("widgets", I, "Botões da barra", "\uE706", "Widgets",
                "Clima e notícias no canto da barra.",
                1, PageTaskbar, "SystemSettings_DesktopTaskbar_Da_ToggleSwitch"),
                Adv, "TaskbarDa", ZeroOne);

            Toggle("traydatetime", I, "Relógio e canto", "\uE787", "Mostrar data e hora",
                "Relógio e data no canto direito da barra.",
                1, PageDateTime, "SystemSettings_DesktopTaskbar_HideSystemTrayDateTime_ToggleSwitch");

            R(Toggle("seconds", I, "Relógio e canto", "\uE823", "Mostrar segundos no relógio",
                "O relógio da barra passa a mostrar os segundos (consome um pouco mais de energia).",
                0, PageDateTime, "SystemSettings_DesktopTaskbar_SecondsInSystrayClock_CheckBox"),
                Adv, "ShowSecondsInSystemClock", ZeroOne);

            R(Toggle("desktopcorner", I, "Relógio e canto", "\uE80F", "Mostrar a área de trabalho pelo canto",
                "Clicar no canto direito da barra minimiza todas as janelas.",
                1, PageTaskbar, "SystemSettings_DesktopTaskbar_Sd_CheckBox"),
                Adv, "TaskbarSd", ZeroOne);

            R(Toggle("badges", I, "Comportamento", "\uE8BD", "Selos de notificação",
                "Mostra contadores (como mensagens não lidas) nos ícones dos apps.",
                1, PageTaskbar, "SystemSettings_Taskbar_Badging_CheckBox"),
                Adv, "TaskbarBadges", ZeroOne);

            R(Toggle("flashing", I, "Comportamento", "\uEA8F", "Piscar apps que pedem atenção",
                "O botão do app pisca quando ele precisa de você.",
                1, PageTaskbar, "SystemSettings_DesktopTaskbar_Flashing_CheckBox"),
                Adv, "TaskbarFlashing", ZeroOne);

            Toggle("share", I, "Comportamento", "\uE72D", "Compartilhar janela pela barra",
                "Em chamadas de vídeo, permite compartilhar qualquer janela passando o mouse no botão dela.",
                1, PageTaskbar, "SystemSettings_DesktopTaskbar_Sn_CheckBox");

            R(Toggle("endtask", I, "Comportamento", "\uE711", "\"Finalizar tarefa\" no clique direito",
                "Encerra apps travados direto pela barra, sem abrir o Gerenciador de Tarefas.",
                0, PageDevelopers, "SystemSettings_Taskbar_Endtask_ToggleSwitch"),
                Adv + @"\TaskbarDeveloperSettings", "TaskbarEndTask", ZeroOne);

            // ---------- Cores do Windows ----------
            const string T = "theme";
            Tweak mode = Choice("colormode", T, "Cores do Windows", "\uE790", "Modo de cor",
                "Claro ou escuro para a barra, o menu Iniciar e os apps. \"Personalizado\" mistura os dois.",
                new[] { "Claro", "Escuro", "Personalizado" }, 1, PageColors,
                "SystemSettings_Personalize_Color_ColorMode_ComboBox");
            mode.FallbackGetter = () =>
            {
                int? sys = Reg.Read(Personalize, "SystemUsesLightTheme");
                int? apps = Reg.Read(Personalize, "AppsUseLightTheme");
                if (!sys.HasValue || !apps.HasValue) return null;
                if (sys.Value == 1 && apps.Value == 1) return 0;
                if (sys.Value == 0 && apps.Value == 0) return 1;
                return 2;
            };

            Tweak tr = R(Toggle("transparency", T, "Cores do Windows", "\uE771", "Efeitos de transparência do Windows",
                "Transparência nativa do Windows na barra, no Iniciar e nas janelas.",
                1, PageColors, "SystemSettings_Personalize_Color_EnableTransparency_ToggleSwitch"),
                Personalize, "EnableTransparency", ZeroOne);
            tr.Broadcast = "ImmersiveColorSet";

            Tweak acc = R(Toggle("accentbar", T, "Cores do Windows", "\uE790", "Cor de destaque na barra e no Iniciar",
                "Usa a cor de destaque do Windows na barra. Só funciona no modo escuro.",
                0, PageColors, "SystemSettings_Personalize_Color_ColorPrevalence_ToggleSwitch"),
                Personalize, "ColorPrevalence", ZeroOne);
            acc.Broadcast = "ImmersiveColorSet";

            Tweak accTitle = R(Toggle("accenttitle", T, "Cores do Windows", "\uE737", "Cor de destaque nas barras de título",
                "Pinta as barras de título e as bordas das janelas com a cor de destaque.",
                0, PageColors, "SystemSettings_Personalize_Color_ColorPrevalenceTitleBar_ToggleSwitch"),
                Dwm, "ColorPrevalence", ZeroOne);
            accTitle.Broadcast = "ImmersiveColorSet";
        }
    }
}
