using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ABiasMaterials
{
    internal sealed class PicoDeviceInfo
    {
        public string Serial { get; set; } = "";
        public string State { get; set; } = "";
        public string Model { get; set; } = "";
        public bool IsReady => string.Equals(State, "device", StringComparison.OrdinalIgnoreCase);
        public string DisplayText => string.IsNullOrWhiteSpace(Model) ? $"{Serial} ({State})" : $"{Model} [{Serial}] ({State})";
    }

    internal sealed class AdbPullReport
    {
        public List<string> AddedFiles { get; } = new List<string>();
        public List<string> UpdatedFiles { get; } = new List<string>();
        public int SkippedUnchanged { get; set; }
        public string ErrorMessage { get; set; } = "";
    }

    internal static class PicoAdbSync
    {
        public const string RemoteExperimentDir = "/sdcard/Android/data/com.abias.picogame/files/ExperimentData";

        public static string LocateAdb(string customPath = null)
        {
            var candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(customPath) && File.Exists(customPath) &&
                string.Equals(Path.GetFileName(customPath), "adb.exe", StringComparison.OrdinalIgnoreCase))
                candidates.Add(customPath);

            string appDir = AppDomain.CurrentDomain.BaseDirectory;
            candidates.Add(Path.Combine(appDir, "adb", "adb.exe"));
            candidates.Add(Path.Combine(appDir, "adb.exe"));

            var parent = Directory.GetParent(appDir.TrimEnd('\\', '/'));
            if (parent != null)
            {
                candidates.Add(Path.Combine(parent.FullName, "adb", "adb.exe"));
            }

            foreach (string envVar in new[] { "ANDROID_HOME", "ANDROID_SDK_ROOT" })
            {
                string sdk = Environment.GetEnvironmentVariable(envVar);
                if (!string.IsNullOrWhiteSpace(sdk))
                    candidates.Add(Path.Combine(sdk, "platform-tools", "adb.exe"));
            }

            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string segment in pathEnv.Split(Path.PathSeparator))
            {
                if (!string.IsNullOrWhiteSpace(segment))
                    candidates.Add(Path.Combine(segment.Trim(), "adb.exe"));
            }

            candidates.Add(@"D:\UE5\AndroidSDK\platform-tools\adb.exe");
            candidates.Add(@"D:\DevTools\AndroidTool\SDK\platform-tools\adb.exe");
            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Android", "Sdk", "platform-tools", "adb.exe"));

            foreach (string candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
                        return Path.GetFullPath(candidate);
                }
                catch { }
            }
            return null;
        }

        public static List<PicoDeviceInfo> ListDevices(string adbPath)
        {
            var result = RunAdb(adbPath, "devices -l", 10000);
            if (result.ExitCode != 0)
                throw new IOException($"无法运行 ADB：{result.StdErr}");

            var devices = new List<PicoDeviceInfo>();
            foreach (string rawLine in result.StdOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = rawLine.Trim();
                if (line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("*", StringComparison.Ordinal))
                    continue;

                var parts = Regex.Split(line, @"\s+");
                if (parts.Length < 2 || !IsSafeSerial(parts[0])) continue;

                var info = new PicoDeviceInfo { Serial = parts[0], State = parts[1] };
                foreach (string part in parts.Skip(2))
                {
                    if (part.StartsWith("model:", StringComparison.OrdinalIgnoreCase))
                        info.Model = part.Substring(6).Replace('_', ' ');
                }
                devices.Add(info);
            }
            return devices;
        }

        public static AdbPullReport PullIncremental(string adbPath, string deviceSerial, string localDir)
        {
            var report = new AdbPullReport();
            string devArg = DeviceArgument(deviceSerial);
            Directory.CreateDirectory(localDir);
            string root = Path.GetFullPath(localDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            var ls = RunAdb(adbPath, $"{devArg}shell \"ls -l {RemoteExperimentDir}\"", 15000);
            if (ls.ExitCode != 0 || ls.StdOut.IndexOf("No such file", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                report.ErrorMessage = "头显上尚未找到实验数据目录（请确认已运行新版 ABias 实验并至少完成一个试次）。";
                return report;
            }

            var remoteFiles = ParseRemoteCsvListing(ls.StdOut);
            if (remoteFiles.Count == 0)
            {
                // Fallback to simple name listing if ls -l format differs on some Android builds.
                var simple = RunAdb(adbPath, $"{devArg}shell \"ls {RemoteExperimentDir}\"", 15000);
                if (simple.ExitCode == 0)
                {
                    foreach (string name in simple.StdOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (IsSafeCsvFileName(name))
                            remoteFiles[name] = -1;
                    }
                }
            }

            if (remoteFiles.Count == 0)
            {
                report.ErrorMessage = "头显实验数据目录为空，没有可拉取的 CSV 文件。";
                return report;
            }

            foreach (var kv in remoteFiles.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                string fileName = kv.Key;
                long remoteSize = kv.Value;
                if (!IsSafeCsvFileName(fileName))
                    throw new InvalidDataException("无效的头显 CSV 文件名。");
                string localPath = Path.GetFullPath(Path.Combine(root, fileName));
                if (!localPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("拒绝写入实验数据目录之外的路径。");
                bool existed = File.Exists(localPath);

                if (existed && remoteSize >= 0 && new FileInfo(localPath).Length == remoteSize)
                {
                    report.SkippedUnchanged++;
                    continue;
                }

                string tempPath = Path.Combine(root, Guid.NewGuid().ToString("N") + ".pulling");
                try
                {
                    var pull = RunAdb(adbPath, $"{devArg}pull \"{RemoteExperimentDir}/{fileName}\" \"{tempPath}\"", 30000);
                    if (pull.ExitCode != 0 || !File.Exists(tempPath))
                    {
                        report.ErrorMessage = $"拉取 {fileName} 失败：{pull.StdErr} {pull.StdOut}".Trim();
                        continue;
                    }
                    if (File.Exists(localPath))
                        File.Replace(tempPath, localPath, null);
                    else
                        File.Move(tempPath, localPath);

                    if (existed) report.UpdatedFiles.Add(localPath);
                    else report.AddedFiles.Add(localPath);
                }
                finally
                {
                    if (File.Exists(tempPath))
                    {
                        try { File.Delete(tempPath); } catch { }
                    }
                }
            }

            return report;
        }

        public static void PushWirelessConfig(string adbPath, string deviceSerial, string serverUrl, string pairCode)
        {
            string devArg = DeviceArgument(deviceSerial);
            var mkdir = RunAdb(adbPath, $"{devArg}shell \"mkdir -p {RemoteExperimentDir}\"", 10000);
            if (mkdir.ExitCode != 0)
                throw new IOException($"创建头显实验目录失败：{mkdir.StdErr} {mkdir.StdOut}".Trim());

            string json = $"{{\n  \"serverUrl\": \"{EscapeJson(serverUrl)}\",\n  \"pairCode\": \"{EscapeJson(pairCode)}\",\n  \"enabled\": true\n}}\n";
            string tempFile = Path.Combine(Path.GetTempPath(), "abias_wireless_" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                File.WriteAllText(tempFile, json, new UTF8Encoding(false));
                var push = RunAdb(adbPath, $"{devArg}push \"{tempFile}\" \"{RemoteExperimentDir}/wireless.json\"", 15000);
                if (push.ExitCode != 0)
                    throw new IOException($"写入头显无线配置失败：{push.StdErr} {push.StdOut}".Trim());
            }
            finally
            {
                if (File.Exists(tempFile))
                {
                    try { File.Delete(tempFile); } catch { }
                }
            }
        }

        private static Dictionary<string, long> ParseRemoteCsvListing(string lsOutput)
        {
            var files = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            var rx = new Regex(@"^-\S+\s+\d+\s+\S+\s+\S+\s+(\d+)\s+\d{4}-\d{2}-\d{2}\s+\d{2}:\d{2}\s+(.+)$");
            foreach (string rawLine in lsOutput.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var m = rx.Match(rawLine);
                if (!m.Success) continue;
                string name = m.Groups[2].Value;
                if (!IsSafeCsvFileName(name)) continue;
                if (long.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long size))
                    files[name] = size;
            }
            return files;
        }

        internal static bool IsSafeCsvFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 255 || name != name.Trim() ||
                !name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) || name.Length <= 4 ||
                name.Contains("..") || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                name.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 || Path.IsPathRooted(name))
                return false;

            string stem = name.Split('.')[0].TrimEnd();
            return !Regex.IsMatch(stem, @"\A(?:CON|PRN|AUX|NUL|CLOCK\$|CONIN\$|CONOUT\$|(?:COM|LPT)[0-9¹²³])\z",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        private static bool IsSafeSerial(string serial) =>
            serial != null && Regex.IsMatch(serial, @"\A[A-Za-z0-9][A-Za-z0-9._:-]{0,127}\z");

        private static string DeviceArgument(string serial)
        {
            if (!IsSafeSerial(serial)) throw new ArgumentException("无效的 ADB 设备序列号。");
            return $"-s \"{serial}\" ";
        }

        private static string EscapeJson(string s)
        {
            return (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        private static (int ExitCode, string StdOut, string StdErr) RunAdb(string adbPath, string arguments, int timeoutMs)
        {
            if (string.IsNullOrWhiteSpace(adbPath) || !File.Exists(adbPath))
                throw new FileNotFoundException("未找到 adb.exe。请将 adb 放到程序同目录的 adb 文件夹，或指定 Android SDK 路径。");

            var psi = new ProcessStartInfo
            {
                FileName = adbPath,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            using (var proc = Process.Start(psi))
            {
                var timer = Stopwatch.StartNew();
                var stdout = proc.StandardOutput.ReadToEndAsync();
                var stderr = proc.StandardError.ReadToEndAsync();
                if (!proc.WaitForExit(timeoutMs) ||
                    !Task.WaitAll(new Task[] { stdout, stderr }, Math.Max(0, timeoutMs - (int)timer.ElapsedMilliseconds)))
                {
                    try { if (!proc.HasExited) proc.Kill(); } catch { }
                    throw new TimeoutException("ADB 执行超时，请检查 USB 连接与头显授权弹窗。");
                }
                return (proc.ExitCode, stdout.Result, stderr.Result);
            }
        }
    }
}
