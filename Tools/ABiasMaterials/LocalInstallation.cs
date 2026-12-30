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

        public static string GetLibrary()
        {
            try
            {
                if (File.Exists(SettingsPath))
                {
                    string saved = File.ReadAllText(SettingsPath).Trim();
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
                    return Path.Combine(folder.FullName, "Saved", "ABiasDatasets");
                folder = folder.Parent;
            }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ABiasDatasets");
        }

        public static void RememberLibrary(string library)
        {
            Directory.CreateDirectory(UserData);
            File.WriteAllText(SettingsPath, Path.GetFullPath(library), new UTF8Encoding(false));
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
                    shortcut.Description = "ABias 实验材料";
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
