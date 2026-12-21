using System;
using System.Linq;
using System.Reflection;
using System.Runtime.Versioning;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

[assembly: AssemblyTitle("Taskbar Studio")]
[assembly: AssemblyProduct("Taskbar Studio")]
[assembly: AssemblyDescription("Personalize a barra de tarefas do Windows")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]
[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace TaskbarStudio
{
    static class Program
    {
        const string MutexName = "TaskbarStudio.SingleInstance";
        const string ShowEventName = "TaskbarStudio.ShowWindow";
        const string ExitEventName = "TaskbarStudio.Exit";   // usado pelo instalador para fechar o app

        [STAThread]
        static void Main(string[] args)
        {
            bool created;
            using (Mutex mutex = new Mutex(true, MutexName, out created))
            using (EventWaitHandle showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName))
            using (EventWaitHandle exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName))
            {
                if (args.Any(a => string.Equals(a, "--exit", StringComparison.OrdinalIgnoreCase)))
                {
                    // Usado pelos instaladores: pede para a instância aberta sair e espera ela terminar,
                    // para os arquivos não ficarem em uso.
                    if (!created)
                    {
                        exitEvent.Set();
                        try { if (mutex.WaitOne(10000)) mutex.ReleaseMutex(); }
                        catch (AbandonedMutexException) { }
                    }
                    if (args.Any(a => string.Equals(a, "--cleanup", StringComparison.OrdinalIgnoreCase)))
                    {
                        // Desinstalação: tira o "iniciar com o Windows", que o próprio app grava.
                        try { Store.SetStartup(false); } catch { }
                    }
                    return;
                }

                if (!created)
                {
                    // Já está aberto: só pede para a instância existente mostrar a janela.
                    showEvent.Set();
                    return;
                }

                System.Windows.Forms.Application.EnableVisualStyles();
                bool startInTray = args.Any(a => string.Equals(a, "--tray", StringComparison.OrdinalIgnoreCase));

                Application app = new Application();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                app.DispatcherUnhandledException += (o, e) =>
                {
                    Store.Log(e.Exception);
                    MessageBox.Show("Ocorreu um erro inesperado:\n\n" + e.Exception.Message +
                                    "\n\nDetalhes em " + Store.LogPath, "Taskbar Studio",
                                    MessageBoxButton.OK, MessageBoxImage.Warning);
                    e.Handled = true;
                };
                AppDomain.CurrentDomain.UnhandledException += (o, e) =>
                {
                    Exception ex = e.ExceptionObject as Exception;
                    if (ex != null) Store.Log(ex);
                    AccentEngine.ResetAll();
                    DockEngine.ResetRegions();
                };

                MainUi ui = new MainUi(app);

                Thread listener = new Thread(() =>
                {
                    while (true)
                    {
                        showEvent.WaitOne();
                        app.Dispatcher.BeginInvoke(new Action(ui.ShowWindow));
                    }
                });
                listener.IsBackground = true;
                listener.Start();

                Thread exitListener = new Thread(() =>
                {
                    exitEvent.WaitOne();
                    app.Dispatcher.BeginInvoke(new Action(ui.Exit));
                });
                exitListener.IsBackground = true;
                exitListener.Start();

                if (!startInTray) ui.ShowWindow();
                app.Run();
                GC.KeepAlive(mutex);
            }
        }
    }
}
