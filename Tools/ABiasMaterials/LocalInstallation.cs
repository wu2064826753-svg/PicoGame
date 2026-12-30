using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace ABiasMaterials
{
    internal static class LocalInstallation
    {
        private static readonly string UserData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ABiasMaterials");
        private static readonly string SettingsPath = Path.Combine(UserData, "library.txt");
        internal static string ExperimentConfigPath => Path.Combine(UserData, ExperimentRuntimeConfig.FileName);
        private static readonly string ExportSettingsPath = Path.Combine(UserData, "export_dir.txt");

        private static readonly string AdbSettingsPath = Path.Combine(UserData, "adb_path.txt");

        public static string GetCustomAdbPath()
        {
            try
            {
                string path = File.ReadAllText(AdbSettingsPath).Trim();
                return IsAdbExecutable(path) ? path : null;
            }
            catch (Exception error) when (MaterialImporter.IsFileError(error))
            {
                return null;
            }
        }

        private static bool IsAdbExecutable(string path)
        {
            return !string.IsNullOrWhiteSpace(path) && File.Exists(path) &&
                string.Equals(Path.GetFileName(path), "adb.exe", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Path.GetFullPath(path), path, StringComparison.OrdinalIgnoreCase);
        }

        public static void RememberCustomAdbPath(string path)
        {
            if (!IsAdbExecutable(path))
                throw new ArgumentException("请选择文件名为 adb.exe 的有效可执行文件。");
            Directory.CreateDirectory(UserData);
            File.WriteAllText(AdbSettingsPath, path, new UTF8Encoding(false));
        }

        public static string GetLibrary()
        {
            return ResolveRememberedOrProject(SettingsPath, "ABiasDatasets", "ABiasDatasets");
        }

        public static string GetExportWorkspace()
        {
            return ResolveRememberedOrProject(ExportSettingsPath, "PicoExports", "ABiasExports");
        }

        private static string ResolveRememberedOrProject(string settingFile, string savedSubDir, string docsSubDir)
        {
            try
            {
                if (File.Exists(settingFile))
                {
                    string saved = File.ReadAllText(settingFile).Trim();
                    if (Path.IsPathRooted(saved))
                        return Path.GetFullPath(saved);
                }
            }
            catch (Exception error) when (MaterialImporter.IsFileError(error))
            {
                // A portable copy can still find its project when user preferences are unavailable.
            }
            var folder = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (folder != null)
            {
                if (File.Exists(Path.Combine(folder.FullName, "ABias_Environment.uproject")))
                    return Path.Combine(folder.FullName, "Saved", savedSubDir);
                folder = folder.Parent;
            }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), docsSubDir);
        }

        public static void RememberLibrary(string library)
        {
            Directory.CreateDirectory(UserData);
            File.WriteAllText(SettingsPath, Path.GetFullPath(library), new UTF8Encoding(false));
        }

        public static void RememberExportWorkspace(string exportDir)
        {
            Directory.CreateDirectory(UserData);
            File.WriteAllText(ExportSettingsPath, Path.GetFullPath(exportDir), new UTF8Encoding(false));
        }

        public static string Install(string library)
        {
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(programs) || string.IsNullOrWhiteSpace(local))
                throw new IOException("无法找到当前 Windows 用户的开始菜单或应用目录。");

            string directory = Path.Combine(local, "Programs", "ABiasMaterials");
            string executable = Path.Combine(directory, "ABiasMaterials.exe");
            Directory.CreateDirectory(directory);
            string source = Assembly.GetExecutingAssembly().Location;
            if (!string.Equals(source, executable, StringComparison.OrdinalIgnoreCase))
            {
                string staging = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    File.Copy(source, staging);
                    if (File.Exists(executable))
                        File.Replace(staging, executable, null);
                    else
                        File.Move(staging, executable);
                }
                finally
                {
                    if (File.Exists(staging))
                        File.Delete(staging);
                }

                // Also carry bundled minimal adb folder if present next to the portable exe.
                string sourceAdbDir = Path.Combine(Path.GetDirectoryName(source) ?? "", "adb");
                if (Directory.Exists(sourceAdbDir))
                {
                    string targetAdbDir = Path.Combine(directory, "adb");
                    Directory.CreateDirectory(targetAdbDir);
                    foreach (string file in Directory.GetFiles(sourceAdbDir))
                    {
                        string dest = Path.Combine(targetAdbDir, Path.GetFileName(file));
                        File.Copy(file, dest, true);
                    }
                }
            }
            CreateShortcut(Path.Combine(programs, "ABias 实验材料.lnk"), executable, directory);
            RememberLibrary(library);
            return executable;
        }

        private static void CreateShortcut(string shortcutPath, string executable, string directory)
        {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell", true);
            dynamic shell = Activator.CreateInstance(shellType);
            try
            {
                dynamic shortcut = shell.CreateShortcut(shortcutPath);
                try
                {
                    shortcut.TargetPath = executable;
                    shortcut.WorkingDirectory = directory;
                    shortcut.Description = "ABias 实验材料与数据管理";
                    shortcut.Save();
                }
                finally
                {
                    Marshal.ReleaseComObject(shortcut);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(shell);
            }
        }
    }
}
