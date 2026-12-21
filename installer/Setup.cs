using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

[assembly: AssemblyTitle("Instalador do Taskbar Studio")]
[assembly: AssemblyProduct("Taskbar Studio")]
[assembly: AssemblyDescription("Instala o Taskbar Studio")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]
[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace TaskbarStudioSetup
{
    /// <summary>
    /// Instalador por usuário (sem pedir administrador). O mesmo exe serve de desinstalador
    /// quando é chamado com /uninstall. Use /silent para instalar ou remover sem janelas.
    /// </summary>
    static class Setup
    {
        const string AppName = "Taskbar Studio";
        const string Version = "1.1.0";
        const string Publisher = "Taskbar Studio";
        const string ExeName = "TaskbarStudio.exe";
        const string UninstallerName = "Desinstalar.exe";
        const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\TaskbarStudio";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "TaskbarStudio";

        static string InstallDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppName); }
        }
        static string AppExe { get { return Path.Combine(InstallDir, ExeName); } }
        static string StartMenuLink
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName + ".lnk"); }
        }
        static string DesktopLink
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk"); }
        }
        static string DataDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TaskbarStudio"); }
        }

        [STAThread]
        static int Main(string[] args)
        {
            bool silent = Has(args, "/silent");
            try
            {
                if (Has(args, "/uninstall")) return Uninstall(args, silent);
                if (silent)
                {
                    Install(Has(args, "/desktop"), Has(args, "/startup") || IsStartupOn(), false, null);
                    return 0;
                }
                new Application().Run(new SetupWindow().Window);
                return 0;
            }
            catch (Exception ex)
            {
                if (!silent) MessageBox.Show("Não foi possível concluir:\n\n" + ex.Message, AppName, MessageBoxButton.OK, MessageBoxImage.Error);
                return 1;
            }
        }

        static bool Has(string[] args, string flag)
        {
            return args.Any(a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));
        }

        public static string InstalledVersion()
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(UninstallKey))
                return k == null ? null : k.GetValue("DisplayVersion") as string;
        }

        public static bool IsStartupOn()
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
                return k != null && k.GetValue(RunName) != null;
        }

        // ================================================================
        //  Instalar
        // ================================================================

        public static void Install(bool desktop, bool startup, bool launch, Action<string> progress)
        {
            Action<string> say = progress ?? (s => { });

            say("Fechando o Taskbar Studio, se estiver aberto…");
            CloseRunningApp();

            say("Copiando arquivos…");
            Directory.CreateDirectory(InstallDir);
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.TaskbarStudio.exe"))
            using (FileStream f = File.Create(AppExe))
                s.CopyTo(f);
            string self = Assembly.GetExecutingAssembly().Location;
            string uninstaller = Path.Combine(InstallDir, UninstallerName);
            if (!string.Equals(Path.GetFullPath(self), Path.GetFullPath(uninstaller), StringComparison.OrdinalIgnoreCase))
                File.Copy(self, uninstaller, true);

            say("Criando atalhos…");
            CreateShortcut(StartMenuLink, AppExe, "Personalize a barra de tarefas do Windows");
            if (desktop) CreateShortcut(DesktopLink, AppExe, "Personalize a barra de tarefas do Windows");
            else if (File.Exists(DesktopLink)) File.Delete(DesktopLink);

            say("Registrando no Windows…");
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (startup) k.SetValue(RunName, "\"" + AppExe + "\" --tray");
                else if (k.GetValue(RunName) != null) k.DeleteValue(RunName);
            }
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                k.SetValue("DisplayName", AppName);
                k.SetValue("DisplayVersion", Version);
                k.SetValue("Publisher", Publisher);
                k.SetValue("DisplayIcon", AppExe + ",0");
                k.SetValue("InstallLocation", InstallDir);
                k.SetValue("UninstallString", "\"" + uninstaller + "\" /uninstall");
                k.SetValue("QuietUninstallString", "\"" + uninstaller + "\" /uninstall /silent");
                k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
                k.SetValue("EstimatedSize", (int)(DirSize(InstallDir) / 1024), RegistryValueKind.DWord);
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }

            if (launch)
            {
                say("Abrindo o Taskbar Studio…");
                Process.Start(new ProcessStartInfo(AppExe) { UseShellExecute = true, WorkingDirectory = InstallDir });
            }
            say("Pronto");
        }

        static long DirSize(string dir)
        {
            return new DirectoryInfo(dir).GetFiles().Sum(f => f.Length);
        }

        /// <summary>
        /// Pede para o app sair do jeito normal (assim a barra volta ao visual padrão);
        /// se não responder, encerra o processo.
        /// </summary>
        static void CloseRunningApp()
        {
            Process[] procs = Process.GetProcessesByName("TaskbarStudio");
            if (procs.Length == 0) return;
            EventWaitHandle ev;
            if (EventWaitHandle.TryOpenExisting("TaskbarStudio.Exit", out ev))
                using (ev) ev.Set();
            foreach (Process p in procs)
            {
                try
                {
                    if (!p.WaitForExit(6000)) { p.Kill(); p.WaitForExit(3000); }
                }
                catch { }
            }
            Thread.Sleep(300);
        }

        static void CreateShortcut(string lnk, string target, string description)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(lnk));
            IShellLinkW link = (IShellLinkW)new ShellLink();
            link.SetPath(target);
            link.SetWorkingDirectory(Path.GetDirectoryName(target));
            link.SetDescription(description);
            link.SetIconLocation(target, 0);
            ((IPersistFile)link).Save(lnk, true);
            Marshal.ReleaseComObject(link);
        }

        // ================================================================
        //  Desinstalar
        // ================================================================

        static int Uninstall(string[] args, bool silent)
        {
            // O exe não consegue apagar a si mesmo: roda uma cópia temporária.
            string self = Assembly.GetExecutingAssembly().Location;
            if (!Has(args, "/fromtemp") && self.StartsWith(InstallDir, StringComparison.OrdinalIgnoreCase))
            {
                string tmp = Path.Combine(Path.GetTempPath(), "TaskbarStudio-Desinstalar-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".exe");
                File.Copy(self, tmp, true);
                // A cópia espera este processo terminar para conseguir apagar a pasta inteira.
                Process.Start(new ProcessStartInfo(tmp, "/uninstall /fromtemp /parent " + Process.GetCurrentProcess().Id + (silent ? " /silent" : ""))
                {
                    UseShellExecute = false,
                });
                return 0;
            }

            int parentIndex = Array.FindIndex(args, a => string.Equals(a, "/parent", StringComparison.OrdinalIgnoreCase));
            int parentId;
            if (parentIndex >= 0 && parentIndex + 1 < args.Length && int.TryParse(args[parentIndex + 1], out parentId))
            {
                try { Process.GetProcessById(parentId).WaitForExit(15000); } catch { }
            }

            if (!silent && MessageBox.Show("Remover o Taskbar Studio deste computador?\n\nA barra de tarefas volta ao visual padrão do Windows.",
                    "Desinstalar o " + AppName, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return 0;

            CloseRunningApp();

            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                if (k != null && k.GetValue(RunName) != null) k.DeleteValue(RunName);
            foreach (string l in new[] { StartMenuLink, DesktopLink })
                try { if (File.Exists(l)) File.Delete(l); } catch { }
            try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }

            for (int i = 0; i < 5 && Directory.Exists(InstallDir); i++)
            {
                try { Directory.Delete(InstallDir, true); }
                catch { Thread.Sleep(500); }
            }

            if (!silent && Directory.Exists(DataDir) &&
                MessageBox.Show("Apagar também suas configurações, perfis salvos e o backup da barra?\n\n(" + DataDir + ")\n\nEscolha \"Não\" para mantê-los caso reinstale depois.",
                    "Desinstalar o " + AppName, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
            {
                try { Directory.Delete(DataDir, true); } catch { }
            }

            if (!silent)
                MessageBox.Show("O Taskbar Studio foi removido.", "Desinstalar o " + AppName, MessageBoxButton.OK, MessageBoxImage.Information);

            // Apaga a cópia temporária depois que este processo terminar
            if (Has(args, "/fromtemp"))
            {
                Process.Start(new ProcessStartInfo("cmd.exe", "/c ping 127.0.0.1 -n 3 >nul & del /f /q \"" + self + "\"")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden,
                });
            }
            return 0;
        }

        // ================================================================
        //  COM: atalhos (.lnk)
        // ================================================================

        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        class ShellLink { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder f, int c, IntPtr fd, uint flags);
            void GetIDList(out IntPtr ppidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder s, int c);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string s);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder s, int c);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string s);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder s, int c);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string s);
            void GetHotkey(out short k);
            void SetHotkey(short k);
            void GetShowCmd(out int c);
            void SetShowCmd(int c);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder s, int c, out int i);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string s, int i);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string s, uint r);
            void Resolve(IntPtr hwnd, uint flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string s);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0000010b-0000-0000-C000-000000000046")]
        interface IPersistFile
        {
            void GetClassID(out Guid id);
            [PreserveSig] int IsDirty();
            void Load([MarshalAs(UnmanagedType.LPWStr)] string f, uint mode);
            void Save([MarshalAs(UnmanagedType.LPWStr)] string f, [MarshalAs(UnmanagedType.Bool)] bool remember);
            void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string f);
            void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string f);
        }

        // ================================================================
        //  Janela
        // ================================================================

        sealed class SetupWindow
        {
            public readonly Window Window;
            readonly CheckBox desktop, startup, launch;
            readonly Button primary, cancel;
            readonly TextBlock status, title;
            readonly StackPanel options;
            bool done, busy;

            [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int v, int size);

            public SetupWindow()
            {
                Window = (Window)XamlReader.Parse(Xaml);
                desktop = (CheckBox)Window.FindName("Desktop");
                startup = (CheckBox)Window.FindName("Startup");
                launch = (CheckBox)Window.FindName("Launch");
                primary = (Button)Window.FindName("Primary");
                cancel = (Button)Window.FindName("Cancel");
                status = (TextBlock)Window.FindName("Status");
                title = (TextBlock)Window.FindName("Heading");
                options = (StackPanel)Window.FindName("Options");

                using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.app.ico"))
                {
                    BitmapDecoder d = BitmapDecoder.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    BitmapFrame best = d.Frames.OrderByDescending(f => f.PixelWidth).First();
                    ((Image)Window.FindName("Logo")).Source = best;
                    Window.Icon = d.Frames.OrderBy(f => Math.Abs(f.PixelWidth - 32)).First();
                }

                string installed = InstalledVersion();
                ((TextBlock)Window.FindName("Path")).Text = InstallDir;
                ((TextBlock)Window.FindName("VersionText")).Text = "Versão " + Version +
                    (installed != null ? "  ·  instalada: " + installed : "");
                if (installed != null)
                {
                    title.Text = "Atualizar o Taskbar Studio";
                    primary.Content = "Atualizar";
                    desktop.IsChecked = File.Exists(DesktopLink);
                }
                startup.IsChecked = IsStartupOn();

                Window.SourceInitialized += (o, e) =>
                {
                    IntPtr h = new WindowInteropHelper(Window).Handle;
                    int one = 1, caption = 0x001F1B1B;
                    DwmSetWindowAttribute(h, 20, ref one, 4);
                    DwmSetWindowAttribute(h, 35, ref caption, 4);
                };
                cancel.Click += (o, e) => Window.Close();
                primary.Click += (o, e) => OnPrimary();
                Window.Closing += (o, e) => { if (busy) e.Cancel = true; };
            }

            void OnPrimary()
            {
                if (done) { Window.Close(); return; }
                busy = true;
                primary.IsEnabled = false;
                cancel.IsEnabled = false;
                options.IsEnabled = false;
                bool d = desktop.IsChecked == true, s = startup.IsChecked == true, l = launch.IsChecked == true;
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    Exception error = null;
                    try { Install(d, s, l, msg => Window.Dispatcher.BeginInvoke(new Action(() => status.Text = msg))); }
                    catch (Exception ex) { error = ex; }
                    Window.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        busy = false;
                        if (error != null)
                        {
                            status.Text = "Erro: " + error.Message;
                            primary.IsEnabled = true;
                            cancel.IsEnabled = true;
                            options.IsEnabled = true;
                            return;
                        }
                        done = true;
                        title.Text = "Tudo pronto!";
                        status.Text = "O Taskbar Studio está no Menu Iniciar. Para remover, use Configurações > Aplicativos > Aplicativos instalados.";
                        primary.Content = "Concluir";
                        primary.IsEnabled = true;
                        cancel.Visibility = Visibility.Collapsed;
                    }));
                });
            }

            const string Xaml = @"
<Window xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
        xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
        Title='Instalar o Taskbar Studio' Width='560' SizeToContent='Height' ResizeMode='NoResize'
        WindowStartupLocation='CenterScreen' Background='#FF1B1B1F' Foreground='#FFF3F3F5'
        FontFamily='Segoe UI Variable Text, Segoe UI' FontSize='14' UseLayoutRounding='True'>
  <Window.Resources>
    <Style x:Key='Btn' TargetType='Button'>
      <Setter Property='Foreground' Value='#FFF3F3F5'/>
      <Setter Property='Background' Value='#FF2D2D33'/>
      <Setter Property='BorderBrush' Value='#FF3A3A42'/>
      <Setter Property='Padding' Value='20,7'/>
      <Setter Property='MinWidth' Value='110'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='B' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' CornerRadius='6' Padding='{TemplateBinding Padding}'>
              <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='B' Property='Opacity' Value='0.88'/></Trigger>
              <Trigger Property='IsEnabled' Value='False'><Setter TargetName='B' Property='Opacity' Value='0.45'/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style TargetType='CheckBox'>
      <Setter Property='Foreground' Value='#FFF3F3F5'/>
      <Setter Property='Margin' Value='0,0,0,12'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='CheckBox'>
            <StackPanel Orientation='Horizontal' Background='Transparent'>
              <Border x:Name='Box' Width='20' Height='20' CornerRadius='4' BorderThickness='1' BorderBrush='#FF6B6B75' Background='Transparent' VerticalAlignment='Center'>
                <TextBlock x:Name='Mark' Text='&#xE73E;' FontFamily='Segoe Fluent Icons, Segoe MDL2 Assets' FontSize='12' Foreground='White' HorizontalAlignment='Center' VerticalAlignment='Center' Visibility='Collapsed'/>
              </Border>
              <ContentPresenter Margin='12,0,0,0' VerticalAlignment='Center'/>
            </StackPanel>
            <ControlTemplate.Triggers>
              <Trigger Property='IsChecked' Value='True'>
                <Setter TargetName='Box' Property='Background' Value='#FF5B8DEF'/>
                <Setter TargetName='Box' Property='BorderBrush' Value='#FF5B8DEF'/>
                <Setter TargetName='Mark' Property='Visibility' Value='Visible'/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
  </Window.Resources>
  <StackPanel Margin='32,28,32,24'>
    <StackPanel Orientation='Horizontal'>
      <Image x:Name='Logo' Width='56' Height='56'/>
      <StackPanel Margin='16,0,0,0' VerticalAlignment='Center'>
        <TextBlock x:Name='Heading' Text='Instalar o Taskbar Studio' FontSize='22' FontWeight='SemiBold'/>
        <TextBlock x:Name='VersionText' Foreground='#FFA1A1AA' FontSize='13' Margin='0,2,0,0'/>
      </StackPanel>
    </StackPanel>
    <TextBlock Text='Personalize a barra de tarefas do Windows: efeitos, cores, modo dock, layout e perfis.' TextWrapping='Wrap' Foreground='#FFC4C4CC' Margin='0,20,0,0'/>
    <Border Background='#FF232328' BorderBrush='#FF2E2E35' BorderThickness='1' CornerRadius='8' Padding='16,12' Margin='0,18,0,0'>
      <StackPanel>
        <TextBlock Text='Pasta de instalação (só para o seu usuário, sem pedir administrador)' Foreground='#FFA1A1AA' FontSize='12'/>
        <TextBlock x:Name='Path' Margin='0,4,0,0' TextTrimming='CharacterEllipsis'/>
      </StackPanel>
    </Border>
    <StackPanel x:Name='Options' Margin='2,20,0,0'>
      <CheckBox x:Name='Desktop' Content='Criar atalho na área de trabalho' IsChecked='True'/>
      <CheckBox x:Name='Startup' Content='Iniciar com o Windows (minimizado na bandeja)'/>
      <CheckBox x:Name='Launch' Content='Abrir o Taskbar Studio ao terminar' IsChecked='True'/>
    </StackPanel>
    <TextBlock x:Name='Status' Foreground='#FFA1A1AA' FontSize='13' TextWrapping='Wrap' MinHeight='20' Margin='0,6,0,0'/>
    <StackPanel Orientation='Horizontal' HorizontalAlignment='Right' Margin='0,18,0,0'>
      <Button x:Name='Cancel' Style='{StaticResource Btn}' Content='Cancelar' Margin='0,0,10,0'/>
      <Button x:Name='Primary' Style='{StaticResource Btn}' Content='Instalar' Background='#FF5B8DEF' BorderBrush='#FF5B8DEF' Foreground='White' FontWeight='SemiBold' IsDefault='True'/>
    </StackPanel>
  </StackPanel>
</Window>";
        }
    }
}
