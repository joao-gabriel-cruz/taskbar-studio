using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32;

namespace TaskbarStudio
{
    /// <summary>Arquivos do app em %APPDATA%\TaskbarStudio (config, backup e perfis).</summary>
    public static class Store
    {
        public static readonly string Dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TaskbarStudio");

        public static string ConfigPath { get { return Path.Combine(Dir, "config.ini"); } }
        public static string BackupPath { get { return Path.Combine(Dir, "backup-original.ini"); } }
        public static string ProfilesDir { get { return Path.Combine(Dir, "perfis"); } }
        public static string LogPath { get { return Path.Combine(Dir, "erros.log"); } }

        public static Dictionary<string, string> ReadIni(string path)
        {
            Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!File.Exists(path)) return d;
            foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
            {
                string t = line.Trim();
                if (t.Length == 0 || t[0] == '#' || t[0] == ';' || t[0] == '[') continue;
                int i = t.IndexOf('=');
                if (i <= 0) continue;
                d[t.Substring(0, i).Trim()] = t.Substring(i + 1).Trim();
            }
            return d;
        }

        public static void WriteIni(string path, IDictionary<string, string> d, string comment)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            StringBuilder sb = new StringBuilder();
            if (comment != null) sb.AppendLine("# " + comment);
            foreach (KeyValuePair<string, string> kv in d) sb.AppendLine(kv.Key + "=" + kv.Value);
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }

        public static string SafeFileName(string name)
        {
            char[] bad = Path.GetInvalidFileNameChars();
            string s = new string(name.Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim();
            return s.Length == 0 ? "perfil" : s;
        }

        /// <summary>Lista (nome, caminho) dos perfis salvos.</summary>
        public static List<KeyValuePair<string, string>> ListProfiles()
        {
            List<KeyValuePair<string, string>> list = new List<KeyValuePair<string, string>>();
            if (!Directory.Exists(ProfilesDir)) return list;
            foreach (string f in Directory.GetFiles(ProfilesDir, "*.ini").OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase))
            {
                string name;
                if (!ReadIni(f).TryGetValue("name", out name) || string.IsNullOrEmpty(name))
                    name = Path.GetFileNameWithoutExtension(f);
                list.Add(new KeyValuePair<string, string>(name, f));
            }
            return list;
        }

        // ---------- Iniciar com o Windows ----------
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "TaskbarStudio";

        public static string ExePath { get { return System.Reflection.Assembly.GetExecutingAssembly().Location; } }

        public static bool GetStartup()
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
            {
                return k != null && k.GetValue(RunName) != null;
            }
        }

        public static void SetStartup(bool on)
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) k.SetValue(RunName, "\"" + ExePath + "\" --tray");
                else if (k.GetValue(RunName) != null) k.DeleteValue(RunName);
            }
        }

        public static void Log(Exception ex)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.AppendAllText(LogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + ex + Environment.NewLine + Environment.NewLine);
            }
            catch { }
        }
    }

    public class Preset
    {
        public string Name, Desc, BarColor;
        public Dictionary<string, string> Values = new Dictionary<string, string>();

        static Preset P(string name, string desc, string bar, params string[] kv)
        {
            Preset p = new Preset();
            p.Name = name; p.Desc = desc; p.BarColor = bar;
            foreach (string s in kv)
            {
                int i = s.IndexOf('=');
                p.Values[s.Substring(0, i)] = s.Substring(i + 1);
            }
            return p;
        }

        public static readonly Preset[] All =
        {
            P("Padrão do Windows", "Volta ao visual original do Windows 11.", "#C81C1C1C",
              "position=0", "align=1", "search=3", "taskview=1", "glom=0", "iconsize=1", "size=0", "seconds=0",
              "effect.mode=0", "effect.maxOn=0", "dock.on=0"),
            P("Minimalista", "Só os apps, com a barra totalmente transparente.", "#00000000",
              "align=1", "search=0", "taskview=0", "widgets=0",
              "effect.mode=1", "effect.maxOn=1", "effect.maxMode=0", "dock.on=0"),
            P("Clássico", "Ícones à esquerda e rótulos, como no Windows 10.", "#F0202020",
              "align=0", "search=3", "taskview=1", "glom=2",
              "effect.mode=2", "effect.color=#202020", "effect.opacity=94", "effect.maxOn=0", "dock.on=0"),
            P("Vidro fosco", "Acrílico escuro e suave sobre o papel de parede.", "#66101018",
              "align=1", "effect.mode=3", "effect.color=#101018", "effect.opacity=35", "effect.maxOn=0", "dock.on=0"),
            P("Meia-noite", "Azul profundo; fica sólida com janela maximizada.", "#E60B1026",
              "align=1", "search=1", "effect.mode=2", "effect.color=#0B1026", "effect.opacity=90",
              "effect.maxOn=1", "effect.maxMode=1", "dock.on=0"),
            P("Produtividade", "Ícones à esquerda, segundos no relógio e Finalizar tarefa.", "#F21C1C1E",
              "align=0", "search=1", "glom=1", "seconds=1", "endtask=1",
              "effect.mode=0", "effect.maxOn=0", "dock.on=0"),
            P("Dock (estilo Mac)", "Barra do tamanho dos ícones, flutuando com cantos arredondados.", "#00000000",
              "align=1", "search=0", "taskview=0", "widgets=0",
              "effect.mode=2", "effect.color=#1C1C1E", "effect.opacity=72", "dock.on=1", "dock.tray=1", "dock.radius=14"),
        };
    }
}
