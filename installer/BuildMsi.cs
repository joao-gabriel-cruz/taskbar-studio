using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

// Gera o TaskbarStudio-x.y.z.msi usando só o que vem no Windows: msi.dll (API do Windows
// Installer) e makecab.exe. Sem WiX.
//
// Uso: BuildMsi.exe <TaskbarStudio.exe> <app.ico> <saida.msi> <versao>
//
// Pacote por usuário (não pede administrador): instala em %LOCALAPPDATA%\Programs\Taskbar Studio,
// cria atalho no Menu Iniciar e (propriedade DESKTOPSHORTCUT=1, padrão) na área de trabalho.
// Atualização maior automática pelo UpgradeCode. Ao instalar, atualizar ou remover, fecha o app
// aberto (TaskbarStudio.exe --exit), para a barra voltar ao normal e o arquivo não ficar em uso.
static class BuildMsi
{
    const string UpgradeCode = "{6E3B1F7A-2C4D-4E8B-9A51-7D2F0C9B3E61}";
    const string CompMain = "{3F8A2B61-9C4E-4D7A-B2E5-1A6C8F0D4B92}";
    const string CompStart = "{8B1D4E72-5A3C-4F96-8E21-C7B90A3F5D14}";
    const string CompDesk = "{C2E7A953-1F4B-4D8C-A6E0-5B3D9F217C48}";

    // ---------------- msi.dll ----------------
    [DllImport("msi.dll", CharSet = CharSet.Unicode)] static extern uint MsiOpenDatabase(string path, IntPtr persist, out IntPtr db);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)] static extern uint MsiDatabaseOpenView(IntPtr db, string sql, out IntPtr view);
    [DllImport("msi.dll")] static extern uint MsiViewExecute(IntPtr view, IntPtr rec);
    [DllImport("msi.dll")] static extern uint MsiViewClose(IntPtr view);
    [DllImport("msi.dll")] static extern IntPtr MsiCreateRecord(uint fields);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)] static extern uint MsiRecordSetString(IntPtr rec, uint field, string value);
    [DllImport("msi.dll")] static extern uint MsiRecordSetInteger(IntPtr rec, uint field, int value);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)] static extern uint MsiRecordSetStream(IntPtr rec, uint field, string path);
    [DllImport("msi.dll")] static extern uint MsiDatabaseCommit(IntPtr db);
    [DllImport("msi.dll")] static extern uint MsiCloseHandle(IntPtr h);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)] static extern uint MsiGetSummaryInformation(IntPtr db, string path, uint updates, out IntPtr si);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)] static extern uint MsiSummaryInfoSetProperty(IntPtr si, uint prop, uint type, int ival, ref long ftime, string sval);
    [DllImport("msi.dll")] static extern uint MsiSummaryInfoPersist(IntPtr si);

    static IntPtr db;

    static void Check(uint r, string what)
    {
        if (r != 0) throw new Exception(what + " falhou (erro " + r + ")");
    }

    static void Sql(string sql)
    {
        IntPtr v;
        Check(MsiDatabaseOpenView(db, sql, out v), sql);
        try { Check(MsiViewExecute(v, IntPtr.Zero), sql); }
        finally { MsiViewClose(v); MsiCloseHandle(v); }
    }

    sealed class StreamFile { public string Path; public StreamFile(string p) { Path = p; } }

    /// <summary>INSERT com parâmetros: null = vazio, int = número, StreamFile = conteúdo binário.</summary>
    static void Insert(string table, string cols, params object[] values)
    {
        string[] c = cols.Split(',');
        string sql = "INSERT INTO `" + table + "` (" + string.Join(",", Array.ConvertAll(c, x => "`" + x.Trim() + "`")) +
                     ") VALUES (" + string.Join(",", Array.ConvertAll(c, x => "?")) + ")";
        IntPtr rec = MsiCreateRecord((uint)values.Length);
        try
        {
            for (int i = 0; i < values.Length; i++)
            {
                uint f = (uint)(i + 1);
                object o = values[i];
                if (o == null) continue;
                if (o is int) Check(MsiRecordSetInteger(rec, f, (int)o), "int " + table);
                else if (o is StreamFile) Check(MsiRecordSetStream(rec, f, ((StreamFile)o).Path), "stream " + table);
                else Check(MsiRecordSetString(rec, f, (string)o), "string " + table);
            }
            IntPtr v;
            Check(MsiDatabaseOpenView(db, sql, out v), sql);
            try { Check(MsiViewExecute(v, rec), "INSERT " + table); }
            finally { MsiViewClose(v); MsiCloseHandle(v); }
        }
        finally { MsiCloseHandle(rec); }
    }

    static void SetSummary(IntPtr si, uint prop, string s)
    {
        long ft = 0;
        Check(MsiSummaryInfoSetProperty(si, prop, 30 /*VT_LPSTR*/, 0, ref ft, s), "summary " + prop);
    }

    static void SetSummary(IntPtr si, uint prop, int v)
    {
        long ft = 0;
        Check(MsiSummaryInfoSetProperty(si, prop, 3 /*VT_I4*/, v, ref ft, null), "summary " + prop);
    }

    static string NewGuid() { return Guid.NewGuid().ToString("B").ToUpperInvariant(); }

    static int Main(string[] args)
    {
        if (args.Length < 4)
        {
            Console.Error.WriteLine("Uso: BuildMsi <TaskbarStudio.exe> <app.ico> <saida.msi> <versao>");
            return 2;
        }
        string exe = Path.GetFullPath(args[0]);
        string ico = Path.GetFullPath(args[1]);
        string msi = Path.GetFullPath(args[2]);
        string version = args[3];
        string fileVersion = FileVersionInfo.GetVersionInfo(exe).FileVersion;

        string work = Path.Combine(Path.GetTempPath(), "TaskbarStudioMsi-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(work);
        try
        {
            // ---------- Cabinet com o app (o nome dentro do .cab é a chave da tabela File) ----------
            string staged = Path.Combine(work, "AppExe");
            File.Copy(exe, staged);
            string cab = Path.Combine(work, "app.cab");
            ProcessStartInfo psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "makecab.exe"),
                "/D CompressionType=LZX /D CompressionMemory=21 \"" + staged + "\" \"" + cab + "\"")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            using (Process p = Process.Start(psi)) { p.StandardOutput.ReadToEnd(); p.WaitForExit(); }
            if (!File.Exists(cab)) throw new Exception("makecab não gerou o .cab");

            if (File.Exists(msi)) File.Delete(msi);
            Check(MsiOpenDatabase(msi, (IntPtr)3 /*MSIDBOPEN_CREATE*/, out db), "MsiOpenDatabase");

            CreateTables();

            // ---------- Propriedades ----------
            string[,] props =
            {
                { "ProductCode", NewGuid() },
                { "UpgradeCode", UpgradeCode },
                { "ProductName", "Taskbar Studio" },
                { "ProductVersion", version },
                { "Manufacturer", "Taskbar Studio" },
                { "ProductLanguage", "1033" },
                { "ARPPRODUCTICON", "AppIcon.ico" },
                { "ARPNOMODIFY", "1" },
                { "ARPNOREPAIR", "1" },
                { "ARPCOMMENTS", "Personalize a barra de tarefas do Windows" },
                { "DESKTOPSHORTCUT", "1" },
                { "SecureCustomProperties", "WIX_UPGRADE_DETECTED;DESKTOPSHORTCUT" },
            };
            for (int i = 0; i < props.GetLength(0); i++) Insert("Property", "Property,Value", props[i, 0], props[i, 1]);

            // ---------- Pastas ----------
            Insert("Directory", "Directory,Directory_Parent,DefaultDir", "TARGETDIR", null, "SourceDir");
            Insert("Directory", "Directory,Directory_Parent,DefaultDir", "LocalAppDataFolder", "TARGETDIR", ".");
            Insert("Directory", "Directory,Directory_Parent,DefaultDir", "UserProgramsDir", "LocalAppDataFolder", "Programs");
            Insert("Directory", "Directory,Directory_Parent,DefaultDir", "INSTALLDIR", "UserProgramsDir", "TASKBA~1|Taskbar Studio");
            Insert("Directory", "Directory,Directory_Parent,DefaultDir", "ProgramMenuFolder", "TARGETDIR", ".");
            Insert("Directory", "Directory,Directory_Parent,DefaultDir", "DesktopFolder", "TARGETDIR", ".");

            // ---------- Componentes (chave no HKCU, como pede o Windows Installer para perfis de usuário) ----------
            const string C = "Component,ComponentId,Directory_,Attributes,Condition,KeyPath";
            Insert("Component", C, "MainExe", CompMain, "INSTALLDIR", 4, null, "RegMain");
            Insert("Component", C, "StartMenuShortcut", CompStart, "ProgramMenuFolder", 4, null, "RegStart");
            Insert("Component", C, "DesktopShortcut", CompDesk, "DesktopFolder", 4, "DESKTOPSHORTCUT=\"1\"", "RegDesk");

            Insert("Feature", "Feature,Feature_Parent,Title,Description,Display,Level,Directory_,Attributes",
                "Main", null, "Taskbar Studio", "Personalize a barra de tarefas do Windows", 1, 1, "INSTALLDIR", 0);
            foreach (string comp in new[] { "MainExe", "StartMenuShortcut", "DesktopShortcut" })
                Insert("FeatureComponents", "Feature_,Component_", "Main", comp);

            Insert("File", "File,Component_,FileName,FileSize,Version,Language,Attributes,Sequence",
                "AppExe", "MainExe", "TASKBA~1.EXE|TaskbarStudio.exe", (int)new FileInfo(exe).Length, fileVersion, "0", 0, 1);
            Insert("Media", "DiskId,LastSequence,DiskPrompt,Cabinet,VolumeLabel,Source", 1, 1, null, "#app.cab", null, null);
            Insert("_Streams", "Name,Data", "app.cab", new StreamFile(cab));

            const string R = "Registry,Root,Key,Name,Value,Component_";
            const string Key = @"Software\TaskbarStudio\Installer";
            Insert("Registry", R, "RegMain", 1, Key, "InstallDir", "[INSTALLDIR]", "MainExe");
            Insert("Registry", R, "RegStart", 1, Key, "StartMenuShortcut", "1", "StartMenuShortcut");
            Insert("Registry", R, "RegDesk", 1, Key, "DesktopShortcut", "1", "DesktopShortcut");

            Insert("Icon", "Name,Data", "AppIcon.ico", new StreamFile(ico));
            const string S = "Shortcut,Directory_,Name,Component_,Target,Arguments,Description,Hotkey,Icon_,IconIndex,ShowCmd,WkDir";
            Insert("Shortcut", S, "StartMenuLnk", "ProgramMenuFolder", "TASKBA~1|Taskbar Studio", "StartMenuShortcut",
                "[#AppExe]", null, "Personalize a barra de tarefas do Windows", null, "AppIcon.ico", 0, null, "INSTALLDIR");
            Insert("Shortcut", S, "DesktopLnk", "DesktopFolder", "TASKBA~1|Taskbar Studio", "DesktopShortcut",
                "[#AppExe]", null, "Personalize a barra de tarefas do Windows", null, "AppIcon.ico", 0, null, "INSTALLDIR");

            // ---------- Ações próprias ----------
            // O próprio app vai na tabela Binary e roda de uma cópia temporária: funciona mesmo antes de instalar.
            Insert("Binary", "Name,Data", "AppTool", new StreamFile(exe));
            const string CA = "Action,Type,Source,Target";
            Insert("CustomAction", CA, "CloseApp", 2 + 64, "AppTool", "--exit");                 // exe do Binary, ignora erro
            Insert("CustomAction", CA, "CloseAppCleanup", 2 + 64, "AppTool", "--exit --cleanup");
            Insert("CustomAction", CA, "LaunchApp", 18 + 64 + 128, "AppExe", "--show");          // exe instalado, sem esperar

            // Lembra a pasta escolhida: sem isso, a desinstalação e a atualização usariam a pasta padrão.
            Insert("AppSearch", "Property,Signature_", "INSTALLDIR", "SavedInstallDir");
            Insert("RegLocator", "Signature_,Root,Key,Name,Type", "SavedInstallDir", 1, Key, "InstallDir", 2 /*valor bruto*/);
            Insert("CustomAction", CA, "SetArpLocation", 51, "ARPINSTALLLOCATION", "[INSTALLDIR]");

            // ---------- Atualização ----------
            Insert("Upgrade", "UpgradeCode,VersionMin,VersionMax,Language,Attributes,Remove,ActionProperty",
                UpgradeCode, "0.0.0", version, null, 256 + 512 /*min e máx inclusivos*/, null, "WIX_UPGRADE_DETECTED");

            // ---------- Sequências ----------
            string[,] exec =
            {
                { "FindRelatedProducts", null, "25" },
                { "AppSearch", null, "50" },
                { "CostInitialize", null, "800" },
                { "FileCost", null, "900" },
                { "CostFinalize", null, "1000" },
                { "SetArpLocation", null, "1001" },
                { "MigrateFeatureStates", null, "1200" },
                { "CloseApp", "NOT (REMOVE~=\"ALL\" AND NOT UPGRADINGPRODUCTCODE)", "1390" },
                { "CloseAppCleanup", "REMOVE~=\"ALL\" AND NOT UPGRADINGPRODUCTCODE", "1391" },
                { "InstallValidate", null, "1400" },
                { "RemoveExistingProducts", null, "1401" },
                { "InstallInitialize", null, "1500" },
                { "ProcessComponents", null, "1600" },
                { "UnpublishFeatures", null, "1800" },
                { "RemoveRegistryValues", null, "2600" },
                { "RemoveShortcuts", null, "3200" },
                { "RemoveFiles", null, "3500" },
                { "InstallFiles", null, "4000" },
                { "CreateShortcuts", null, "4500" },
                { "WriteRegistryValues", null, "5000" },
                { "RegisterUser", null, "6000" },
                { "RegisterProduct", null, "6100" },
                { "PublishFeatures", null, "6300" },
                { "PublishProduct", null, "6400" },
                { "InstallFinalize", null, "6600" },
                { "LaunchApp", "NOT REMOVE~=\"ALL\" AND UILevel >= 4", "6700" },
            };
            for (int i = 0; i < exec.GetLength(0); i++)
                Insert("InstallExecuteSequence", "Action,Condition,Sequence", exec[i, 0], exec[i, 1], int.Parse(exec[i, 2]));

            string[,] ui =
            {
                { "FindRelatedProducts", "25" },
                { "AppSearch", "50" },
                { "CostInitialize", "800" },
                { "FileCost", "900" },
                { "CostFinalize", "1000" },
                { "MigrateFeatureStates", "1200" },
                { "ExecuteAction", "1300" },
            };
            for (int i = 0; i < ui.GetLength(0); i++)
                Insert("InstallUISequence", "Action,Condition,Sequence", ui[i, 0], null, int.Parse(ui[i, 1]));

            // ---------- Resumo do pacote ----------
            IntPtr si;
            Check(MsiGetSummaryInformation(db, null, 20, out si), "summary");
            SetSummary(si, 2, "Installation Database");
            SetSummary(si, 3, "Taskbar Studio " + version);
            SetSummary(si, 4, "Taskbar Studio");
            SetSummary(si, 5, "Installer, Taskbar");
            SetSummary(si, 6, "Personalize a barra de tarefas do Windows");
            SetSummary(si, 7, "Intel;1033");
            SetSummary(si, 9, NewGuid());                   // código do pacote
            SetSummary(si, 14, 200);                        // versão mínima do Windows Installer
            SetSummary(si, 15, 2 | 8);                      // arquivos comprimidos + não precisa de administrador
            SetSummary(si, 18, "Taskbar Studio BuildMsi");
            SetSummary(si, 19, 2);
            Check(MsiSummaryInfoPersist(si), "summary persist");
            MsiCloseHandle(si);

            Check(MsiDatabaseCommit(db), "commit");
            MsiCloseHandle(db);
            db = IntPtr.Zero;
            Console.WriteLine("OK: " + msi);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Erro: " + ex.Message);
            if (db != IntPtr.Zero) MsiCloseHandle(db);
            return 1;
        }
        finally
        {
            try { Directory.Delete(work, true); } catch { }
        }
    }

    static void CreateTables()
    {
        Sql("CREATE TABLE `Property` (`Property` CHAR(72) NOT NULL, `Value` LONGCHAR NOT NULL LOCALIZABLE PRIMARY KEY `Property`)");
        Sql("CREATE TABLE `Directory` (`Directory` CHAR(72) NOT NULL, `Directory_Parent` CHAR(72), `DefaultDir` CHAR(255) NOT NULL LOCALIZABLE PRIMARY KEY `Directory`)");
        Sql("CREATE TABLE `Component` (`Component` CHAR(72) NOT NULL, `ComponentId` CHAR(38), `Directory_` CHAR(72) NOT NULL, `Attributes` SHORT NOT NULL, `Condition` CHAR(255), `KeyPath` CHAR(72) PRIMARY KEY `Component`)");
        Sql("CREATE TABLE `Feature` (`Feature` CHAR(38) NOT NULL, `Feature_Parent` CHAR(38), `Title` CHAR(64) LOCALIZABLE, `Description` CHAR(255) LOCALIZABLE, `Display` SHORT, `Level` SHORT NOT NULL, `Directory_` CHAR(72), `Attributes` SHORT NOT NULL PRIMARY KEY `Feature`)");
        Sql("CREATE TABLE `FeatureComponents` (`Feature_` CHAR(38) NOT NULL, `Component_` CHAR(72) NOT NULL PRIMARY KEY `Feature_`, `Component_`)");
        Sql("CREATE TABLE `File` (`File` CHAR(72) NOT NULL, `Component_` CHAR(72) NOT NULL, `FileName` CHAR(255) NOT NULL LOCALIZABLE, `FileSize` LONG NOT NULL, `Version` CHAR(72), `Language` CHAR(20), `Attributes` SHORT, `Sequence` SHORT NOT NULL PRIMARY KEY `File`)");
        Sql("CREATE TABLE `Media` (`DiskId` SHORT NOT NULL, `LastSequence` SHORT NOT NULL, `DiskPrompt` CHAR(64) LOCALIZABLE, `Cabinet` CHAR(255), `VolumeLabel` CHAR(32), `Source` CHAR(72) PRIMARY KEY `DiskId`)");
        Sql("CREATE TABLE `Registry` (`Registry` CHAR(72) NOT NULL, `Root` SHORT NOT NULL, `Key` CHAR(255) NOT NULL LOCALIZABLE, `Name` CHAR(255) LOCALIZABLE, `Value` LONGCHAR LOCALIZABLE, `Component_` CHAR(72) NOT NULL PRIMARY KEY `Registry`)");
        Sql("CREATE TABLE `Shortcut` (`Shortcut` CHAR(72) NOT NULL, `Directory_` CHAR(72) NOT NULL, `Name` CHAR(128) NOT NULL LOCALIZABLE, `Component_` CHAR(72) NOT NULL, `Target` CHAR(72) NOT NULL, `Arguments` CHAR(255), `Description` CHAR(255) LOCALIZABLE, `Hotkey` SHORT, `Icon_` CHAR(72), `IconIndex` SHORT, `ShowCmd` SHORT, `WkDir` CHAR(72) PRIMARY KEY `Shortcut`)");
        Sql("CREATE TABLE `Icon` (`Name` CHAR(72) NOT NULL, `Data` OBJECT NOT NULL PRIMARY KEY `Name`)");
        Sql("CREATE TABLE `Binary` (`Name` CHAR(72) NOT NULL, `Data` OBJECT NOT NULL PRIMARY KEY `Name`)");
        Sql("CREATE TABLE `CustomAction` (`Action` CHAR(72) NOT NULL, `Type` SHORT NOT NULL, `Source` CHAR(72), `Target` CHAR(255) PRIMARY KEY `Action`)");
        Sql("CREATE TABLE `Upgrade` (`UpgradeCode` CHAR(38) NOT NULL, `VersionMin` CHAR(20), `VersionMax` CHAR(20), `Language` CHAR(255), `Attributes` LONG NOT NULL, `Remove` CHAR(255), `ActionProperty` CHAR(72) NOT NULL PRIMARY KEY `UpgradeCode`, `VersionMin`, `VersionMax`, `Language`, `Attributes`)");
        Sql("CREATE TABLE `AppSearch` (`Property` CHAR(72) NOT NULL, `Signature_` CHAR(72) NOT NULL PRIMARY KEY `Property`, `Signature_`)");
        Sql("CREATE TABLE `RegLocator` (`Signature_` CHAR(72) NOT NULL, `Root` SHORT NOT NULL, `Key` CHAR(255) NOT NULL, `Name` CHAR(255), `Type` SHORT PRIMARY KEY `Signature_`)");
        // Vazia, mas o AppSearch consulta essa tabela e falha (erro 2228) se ela não existir
        Sql("CREATE TABLE `Signature` (`Signature` CHAR(72) NOT NULL, `FileName` CHAR(255) NOT NULL, `MinVersion` CHAR(20), `MaxVersion` CHAR(20), `MinSize` LONG, `MaxSize` LONG, `MinDate` LONG, `MaxDate` LONG, `Languages` CHAR(255) PRIMARY KEY `Signature`)");
        Sql("CREATE TABLE `InstallExecuteSequence` (`Action` CHAR(72) NOT NULL, `Condition` CHAR(255), `Sequence` SHORT PRIMARY KEY `Action`)");
        Sql("CREATE TABLE `InstallUISequence` (`Action` CHAR(72) NOT NULL, `Condition` CHAR(255), `Sequence` SHORT PRIMARY KEY `Action`)");
    }
}
