using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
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
        public const string RemoteDatasetsDir = "/sdcard/Android/data/com.abias.picogame/files/ABiasDatasets";

        [DataContract]
        private sealed class DatasetManifestInfo
        {
            [DataMember(Name = "schemaVersion")] public int SchemaVersion { get; set; }
            [DataMember(Name = "datasetId")] public string DatasetId { get; set; }
            [DataMember(Name = "version")] public int Version { get; set; }
            [DataMember(Name = "experimentType")] public string ExperimentType { get; set; }
            [DataMember(Name = "csvFile")] public string CsvFile { get; set; }
            [DataMember(Name = "imageDirectory")] public string ImageDirectory { get; set; }
            [DataMember(Name = "trialCount")] public int TrialCount { get; set; }
            [DataMember(Name = "imageCount")] public int ImageCount { get; set; }
        }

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

        public static bool IsPackageInstalled(string adbPath, string deviceSerial, string packageName)
        {
            if (packageName == null || !Regex.IsMatch(packageName, @"\A[A-Za-z][A-Za-z0-9_]*(?:\.[A-Za-z][A-Za-z0-9_]*)+\z"))
                throw new ArgumentException("无效的 Android 应用包名。");
            var result = RunAdb(adbPath, $"{DeviceArgument(deviceSerial)}shell \"pm list packages {packageName}\"", 15000);
            if (result.ExitCode != 0)
                throw new IOException($"查询头显已安装应用失败：{FormatAdbError(result)}");
            return result.StdOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Any(line => line.Trim() == "package:" + packageName);
        }

        public static AdbPullReport PullIncremental(string adbPath, string deviceSerial, string localDir)
        {
            var report = new AdbPullReport();
            string devArg = DeviceArgument(deviceSerial);
            Directory.CreateDirectory(localDir);
            string root = Path.GetFullPath(localDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            var ls = RunAdb(adbPath, $"{devArg}shell \"ls -l '{RemoteExperimentDir}'\"", 15000);
            if (ls.ExitCode != 0 || ls.StdOut.IndexOf("No such file", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                report.ErrorMessage = "头显上尚未找到实验数据目录（请确认已运行新版 ABias 实验并至少完成一个试次）。";
                return report;
            }

            var remoteFiles = ParseRemoteCsvListing(ls.StdOut);
            if (remoteFiles.Count == 0)
            {
                // Fallback to simple name listing if ls -l format differs on some Android builds.
                var simple = RunAdb(adbPath, $"{devArg}shell \"ls '{RemoteExperimentDir}'\"", 15000);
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
            var mkdir = RunAdb(adbPath, $"{devArg}shell \"mkdir -p '{RemoteExperimentDir}'\"", 10000);
            if (mkdir.ExitCode != 0)
                throw new IOException($"创建头显实验目录失败：{mkdir.StdErr} {mkdir.StdOut}".Trim());

            string json = $"{{\n  \"serverUrl\": \"{EscapeJson(serverUrl)}\",\n  \"pairCode\": \"{EscapeJson(pairCode)}\",\n  \"enabled\": true\n}}\n";
            string tempFile = null;
            try
            {
                byte[] bytes = new UTF8Encoding(false).GetBytes(json);
                tempFile = WriteTempFileWithFallback(
                    "abias_wireless_" + Guid.NewGuid().ToString("N") + ".json", bytes, null);
                var push = RunAdb(adbPath, $"{devArg}push \"{tempFile}\" \"{RemoteExperimentDir}/wireless.json\"", 15000);
                if (push.ExitCode != 0)
                    throw new IOException($"写入头显无线配置失败：{push.StdErr} {push.StdOut}".Trim());
            }
            finally
            {
                TryDeleteTempFile(tempFile);
            }
        }

        public static void PushExperimentConfig(string adbPath, string deviceSerial, ExperimentRuntimeConfig config)
        {
            string device = DeviceArgument(deviceSerial);
            byte[] bytes = config.SerializeUtf8NoBom();
            string remote = RemoteExperimentDir + "/" + ExperimentRuntimeConfig.FileName;
            string staging = remote + ".tmp";
            string preferredDir = Path.GetDirectoryName(LocalInstallation.ExperimentConfigPath);
            string tempFile = WriteTempFileWithFallback(
                "abias_experiment_config_" + Guid.NewGuid().ToString("N") + ".json", bytes, preferredDir);
            try
            {
                var mkdir = RunAdb(adbPath, $"{device}shell \"mkdir -p '{RemoteExperimentDir}'\"", 10000);
                if (mkdir.ExitCode != 0)
                    throw new IOException($"创建头显实验目录失败：{FormatAdbError(mkdir)}");
                var push = RunAdb(adbPath, $"{device}push \"{tempFile}\" \"{staging}\"", 15000);
                if (push.ExitCode != 0)
                    throw new IOException($"传输实验参数失败：{FormatAdbError(push)}");
                string commit = $"[ -f '{staging}' ] && [ -s '{staging}' ] && [ ! -d '{remote}' ] && mv -f '{staging}' '{remote}'";
                var result = RunAdb(adbPath, $"{device}shell \"{commit}\"", 10000);
                if (result.ExitCode != 0)
                    throw new IOException($"校验或替换头显实验参数失败：{FormatAdbError(result)}");
            }
            finally
            {
                TryDeleteTempFile(tempFile);
            }
        }

        private static string FindExperimentProject(string library)
        {
            if (library != null)
            {
                var folder = new DirectoryInfo(library);
                if (folder.Name.Equals("ABiasDatasets", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(folder.Parent?.Name, "Saved", StringComparison.OrdinalIgnoreCase))
                    return folder.Parent.Parent?.FullName;
            }
            foreach (string start in new[] { library, AppDomain.CurrentDomain.BaseDirectory, Environment.CurrentDirectory })
            {
                if (start == null) continue;
                for (var folder = new DirectoryInfo(start); folder != null; folder = folder.Parent)
                    if (File.Exists(Path.Combine(folder.FullName, "ABias_Environment.uproject")))
                        return folder.FullName;
            }
            return null;
        }

        internal static IEnumerable<string> ExperimentConfigPaths(string datasetRootDir)
        {
            yield return LocalInstallation.ExperimentConfigPath;
            string library = null;
            if (!string.IsNullOrWhiteSpace(datasetRootDir) && Path.IsPathRooted(datasetRootDir))
            {
                library = Path.GetFullPath(datasetRootDir);
                yield return Path.Combine(library, ExperimentRuntimeConfig.FileName);
            }
            string project = FindExperimentProject(library);
            if (project != null)
                yield return Path.Combine(project, "Saved", "ExperimentData", ExperimentRuntimeConfig.FileName);
        }

        public static void WriteLocalExperimentConfig(string datasetRootDir, ExperimentRuntimeConfig config)
        {
            byte[] bytes = config.SerializeUtf8NoBom();
            var failures = new List<Exception>();
            foreach (string path in ExperimentConfigPaths(datasetRootDir).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string directory = Path.GetDirectoryName(path);
                string temp = Path.Combine(directory, ".experiment_config_" + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    Directory.CreateDirectory(directory);
                    File.WriteAllBytes(temp, bytes);
                    if (File.Exists(path)) File.Replace(temp, path, null);
                    else File.Move(temp, path);
                }
                catch (Exception ex) when (MaterialImporter.IsFileError(ex))
                {
                    failures.Add(new IOException($"无法保存 {path}：{ex.Message}", ex));
                }
                finally
                {
                    TryDeleteTempFile(temp);
                }
            }
            if (failures.Count > 0) throw new AggregateException("部分本地配置未能写入，请检查保存目录。", failures);
        }

        public static void WriteActivePlanFile(string datasetRootDir, LocalDatasetEntry dataset, DotProbeActivePlan plan)
        {
            if (string.IsNullOrWhiteSpace(datasetRootDir))
                throw new ArgumentException("材料库目录不能为空。");
            string root = Path.GetFullPath(datasetRootDir);
            ValidateDotProbeDataset(dataset, plan, root);
            byte[] bytes = SerializeActivePlan(plan);
            string target = Path.Combine(root, "active_plan.json");
            string temp = Path.Combine(root, ".active_plan." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllBytes(temp, bytes);
                if (File.Exists(target))
                    File.Replace(temp, target, null);
                else
                    File.Move(temp, target);
            }
            finally
            {
                if (File.Exists(temp))
                {
                    try { File.Delete(temp); } catch { }
                }
            }
        }

        public static List<LocalDatasetEntry> ListPublishedDatasets(string datasetRootDir)
        {
            var entries = new List<(LocalDatasetEntry Entry, DateTime LastWriteTime)>();
            if (string.IsNullOrWhiteSpace(datasetRootDir))
                return new List<LocalDatasetEntry>();

            string root;
            try { root = Path.GetFullPath(datasetRootDir); }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                return new List<LocalDatasetEntry>();
            }
            if (!Directory.Exists(root))
                return new List<LocalDatasetEntry>();

            string[] datasetDirs;
            try { datasetDirs = Directory.GetDirectories(root); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return new List<LocalDatasetEntry>();
            }

            foreach (string datasetDir in datasetDirs)
            {
                if (!TryNormalizeDatasetId(Path.GetFileName(datasetDir), out string datasetId))
                    continue;
                string datasetPath = Path.Combine(root, datasetId);
                string[] versionDirs;
                try { versionDirs = Directory.GetDirectories(datasetPath); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    continue;
                }

                foreach (string versionDir in versionDirs)
                {
                    string versionText = Path.GetFileName(versionDir);
                    if (!int.TryParse(versionText, NumberStyles.None, CultureInfo.InvariantCulture, out int version) ||
                        version <= 0 || versionText != version.ToString(CultureInfo.InvariantCulture))
                        continue;

                    string localDir = Path.Combine(datasetPath, versionText);
                    string manifestPath = Path.Combine(localDir, "dataset.json");
                    if (!File.Exists(manifestPath))
                        continue;
                    var manifest = ReadDatasetManifest(manifestPath);
                    if (!MatchesDotProbeManifest(manifest, datasetId, version))
                        continue;

                    DateTime lastWrite;
                    try { lastWrite = Directory.GetLastWriteTime(localDir); }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        lastWrite = DateTime.MinValue;
                    }

                    entries.Add((new LocalDatasetEntry
                    {
                        DatasetId = datasetId,
                        Version = version,
                        ExperimentType = manifest.ExperimentType,
                        TrialCount = Math.Max(0, manifest.TrialCount),
                        ImageCount = Math.Max(0, manifest.ImageCount),
                        DirectoryPath = localDir
                    }, lastWrite));
                }
            }

            return entries
                .OrderByDescending(item => item.LastWriteTime)
                .ThenByDescending(item => item.Entry.DatasetId, StringComparer.OrdinalIgnoreCase)
                .ThenByDescending(item => item.Entry.Version)
                .Select(item => item.Entry)
                .ToList();
        }

        public static void PushDatasetAndPlan(string adbPath, string deviceSerial, LocalDatasetEntry dataset, DotProbeActivePlan plan)
        {
            string localDir = ValidateDotProbeDataset(dataset, plan);
            if (!File.Exists(Path.Combine(localDir, "trials.csv")))
                throw new IOException($"材料包目录缺少 trials.csv：{localDir}");
            if (!Directory.Exists(Path.Combine(localDir, "images")))
                throw new IOException($"材料包目录缺少 images 文件夹：{localDir}");

            string devArg = DeviceArgument(deviceSerial);
            string remoteDataset = $"{RemoteDatasetsDir}/{plan.DatasetId}";
            string remoteVersion = $"{remoteDataset}/{plan.Version.ToString(CultureInfo.InvariantCulture)}";
            string backup = remoteVersion + ".old";
            string incoming = $"{remoteDataset}/.incoming_{DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture)}";
            string remotePlan = $"{RemoteDatasetsDir}/active_plan.json";
            string tempPlan = remotePlan + ".tmp";
            string tempFile = null;

            void Shell(string command, string failure)
            {
                var result = RunAdb(adbPath, $"{devArg}shell \"{command}\"", 30000);
                if (result.ExitCode != 0)
                    throw new IOException($"{failure}：{FormatAdbError(result)}");
            }

            bool stagedPlan = false;
            bool committed = false;
            try
            {
                string preferredTempDir = Path.GetDirectoryName(Path.GetDirectoryName(localDir));
                tempFile = WriteTempFileWithFallback(
                    "abias_active_plan_" + Guid.NewGuid().ToString("N") + ".json",
                    SerializeActivePlan(plan), preferredTempDir);
                Shell($"mkdir -p '{remoteDataset}' && mkdir '{incoming}'", "创建头显临时材料目录失败");
                var push = RunAdb(adbPath, $"{devArg}push \"{localDir}/.\" \"{incoming}/\"", 120000);
                if (push.ExitCode != 0)
                    throw new IOException($"推送材料包到 PICO 失败：{FormatAdbError(push)}");
                Shell($"[ -f '{incoming}/dataset.json' ] && [ -f '{incoming}/trials.csv' ]",
                    "头显临时材料包缺少 dataset.json 或 trials.csv");

                // Stage both transfers before touching the current version.
                stagedPlan = true;
                var pushPlan = RunAdb(adbPath, $"{devArg}push \"{tempFile}\" \"{tempPlan}\"", 30000);
                if (pushPlan.ExitCode != 0)
                    throw new IOException($"推送头显临时运行计划失败：{FormatAdbError(pushPlan)}");

                // Recover an interrupted rename, then keep the backup until the plan is committed.
                string activate =
                    $"[ -f '{tempPlan}' ] && [ ! -d '{remotePlan}' ] && " +
                    $"( [ -d '{remoteVersion}' ] || [ ! -d '{backup}' ] || mv '{backup}' '{remoteVersion}' ) && " +
                    $"rm -rf '{backup}' && " +
                    $"( [ ! -d '{remoteVersion}' ] || mv '{remoteVersion}' '{backup}' ) && " +
                    $"( if mv '{incoming}' '{remoteVersion}'; then " +
                    $"mv -f '{tempPlan}' '{remotePlan}' && exit 0; " +
                    $"mv '{remoteVersion}' '{incoming}' || exit 1; fi; " +
                    $"if [ -d '{backup}' ]; then mv '{backup}' '{remoteVersion}'; fi; exit 1 )";
                Shell(activate, "切换头显材料版本或运行计划失败");
                committed = true;
            }
            finally
            {
                try
                {
                    string cleanup = committed ? $"rm -rf '{backup}'" : $"rm -rf '{incoming}'";
                    if (!committed && stagedPlan)
                        cleanup += $" && rm -f '{tempPlan}'";
                    Shell(cleanup, "清理头显临时文件失败");
                }
                catch (Exception ex) { Debug.WriteLine(ex.Message); }
                TryDeleteTempFile(tempFile);
            }
        }

        /// <summary>
        /// Fast path: when the target headset already holds this dataset version, only
        /// active_plan.json is replaced atomically. Otherwise falls back to a full push.
        /// </summary>
        public static void PushActivePlanOnly(string adbPath, string deviceSerial, LocalDatasetEntry dataset,
            DotProbeActivePlan plan, string preferredTempDir = null)
        {
            string localDir = ValidateDotProbeDataset(dataset, plan);
            string devArg = DeviceArgument(deviceSerial);
            string remoteVersion = $"{RemoteDatasetsDir}/{plan.DatasetId}/{plan.Version.ToString(CultureInfo.InvariantCulture)}";
            string checkCommand = $"[ -f '{remoteVersion}/dataset.json' ] && [ -f '{remoteVersion}/trials.csv' ]";
            var check = RunAdb(adbPath, $"{devArg}shell \"{checkCommand}\"", 15000);
            if (check.ExitCode != 0)
            {
                PushDatasetAndPlan(adbPath, deviceSerial, dataset, plan);
                return;
            }

            string remotePlan = $"{RemoteDatasetsDir}/active_plan.json";
            string staging = remotePlan + ".tmp";
            string tempFile = null;
            bool staged = false;
            try
            {
                string preferred = preferredTempDir;
                if (string.IsNullOrWhiteSpace(preferred))
                    preferred = Path.GetDirectoryName(Path.GetDirectoryName(localDir));
                tempFile = WriteTempFileWithFallback(
                    "abias_active_plan_" + Guid.NewGuid().ToString("N") + ".json",
                    SerializeActivePlan(plan), preferred);
                var push = RunAdb(adbPath, $"{devArg}push \"{tempFile}\" \"{staging}\"", 30000);
                if (push.ExitCode != 0)
                    throw new IOException($"推送运行计划到 PICO 失败：{FormatAdbError(push)}");
                staged = true;
                string commit = $"[ -f '{staging}' ] && [ ! -d '{remotePlan}' ] && mv -f '{staging}' '{remotePlan}'";
                var result = RunAdb(adbPath, $"{devArg}shell \"{commit}\"", 15000);
                if (result.ExitCode != 0)
                    throw new IOException($"替换头显运行计划失败：{FormatAdbError(result)}");
                staged = false;
            }
            finally
            {
                if (staged)
                {
                    try
                    {
                        RunAdb(adbPath, $"{devArg}shell \"rm -f '{staging}'\"", 10000);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine(ex.Message);
                    }
                }
                TryDeleteTempFile(tempFile);
            }
        }

        private static string WriteTempFileWithFallback(string fileName, byte[] bytes, string preferredDir = null)
        {
            var candidates = new List<string>();
            void AddCandidate(string dir)
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(dir))
                        return;
                    string full = Path.GetFullPath(dir);
                    if (!candidates.Contains(full, StringComparer.OrdinalIgnoreCase))
                        candidates.Add(full);
                }
                catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException ||
                    ex is PathTooLongException || ex is UnauthorizedAccessException || ex is IOException)
                {
                    Debug.WriteLine(ex.Message);
                }
            }

            try { AddCandidate(Path.GetTempPath()); } catch { }
            try
            {
                if (!string.IsNullOrWhiteSpace(preferredDir))
                    AddCandidate(Path.Combine(preferredDir, ".abias_tmp"));
            }
            catch { }
            try
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrWhiteSpace(localAppData))
                    AddCandidate(Path.Combine(localAppData, "ABiasMaterials", "temp"));
            }
            catch { }
            try { AddCandidate(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ".abias_tmp")); } catch { }

            UnauthorizedAccessException lastUnauthorized = null;
            IOException lastIOException = null;
            foreach (string dir in candidates)
            {
                try
                {
                    Directory.CreateDirectory(dir);
                    string path = Path.Combine(dir, fileName);
                    File.WriteAllBytes(path, bytes);
                    return path;
                }
                catch (UnauthorizedAccessException ex)
                {
                    lastUnauthorized = ex;
                }
                catch (IOException ex)
                {
                    lastIOException = ex;
                }
            }

            if (lastUnauthorized != null)
                throw lastUnauthorized;
            if (lastIOException != null)
                throw lastIOException;
            throw new IOException($"无法写入临时文件：{fileName}");
        }

        private static void TryDeleteTempFile(string tempFile)
        {
            if (string.IsNullOrWhiteSpace(tempFile))
                return;
            try
            {
                if (File.Exists(tempFile))
                    File.Delete(tempFile);
            }
            catch { }
            try
            {
                string dir = Path.GetDirectoryName(tempFile);
                if (string.IsNullOrEmpty(dir))
                    return;
                string dirName = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (string.Equals(dirName, ".abias_tmp", StringComparison.OrdinalIgnoreCase) &&
                    Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                    Directory.Delete(dir, false);
            }
            catch { }
        }

        private static string ValidateDotProbeDataset(LocalDatasetEntry dataset, DotProbeActivePlan plan, string root = null)
        {
            if (dataset == null || dataset.ExperimentType != "dotProbe")
                throw new ArgumentException("点探测运行计划只能使用点探测材料包。");
            if (plan == null)
                throw new ArgumentException("运行计划不能为空。");
            if (!TryNormalizeDatasetId(dataset.DatasetId, out string datasetId) ||
                !TryNormalizeDatasetId(plan.DatasetId, out string planId))
                throw new ArgumentException("材料包 ID 必须是规范的 D 格式 GUID，不能包含前后空白。");
            if (plan.Version <= 0 || datasetId != planId || dataset.Version != plan.Version)
                throw new ArgumentException("运行计划的材料包 ID 或版本无效或与所选材料包不一致。");
            if (plan.OrderMode != "random" && plan.OrderMode != "sequential")
                throw new ArgumentException("读取模式 orderMode 只能是 random 或 sequential。");
            if (plan.LoopCount < 1 || plan.LoopCount > 100)
                throw new ArgumentException("循环次数 loopCount 必须在 1 到 100 之间。");
            if (string.IsNullOrWhiteSpace(dataset.DirectoryPath))
                throw new ArgumentException("材料包目录不能为空。");

            var selected = new DirectoryInfo(dataset.DirectoryPath);
            root = root ?? selected.Parent?.Parent?.FullName;
            if (string.IsNullOrWhiteSpace(root))
                throw new ArgumentException("材料包目录无效。");
            string localDir = Path.Combine(root, datasetId, plan.Version.ToString(CultureInfo.InvariantCulture));
            if (!string.Equals(selected.FullName, localDir, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("材料包目录与材料库、材料包 ID 或版本不一致，请刷新材料包列表。");
            var manifest = ReadDatasetManifest(Path.Combine(localDir, "dataset.json"));
            if (!MatchesDotProbeManifest(manifest, datasetId, plan.Version))
                throw new InvalidDataException($"材料包清单无效或不是所选点探测材料包：{localDir}");
            plan.DatasetId = planId;
            return localDir;
        }

        private static bool MatchesDotProbeManifest(DatasetManifestInfo manifest, string datasetId, int version)
        {
            return manifest != null && manifest.SchemaVersion == 1 && manifest.Version == version &&
                manifest.ExperimentType == "dotProbe" &&
                TryNormalizeDatasetId(manifest.DatasetId, out string manifestId) && manifestId == datasetId;
        }

        private static bool TryNormalizeDatasetId(string raw, out string datasetId)
        {
            datasetId = null;
            if (!Guid.TryParseExact(raw, "D", out var parsed) ||
                !string.Equals(raw, parsed.ToString("D"), StringComparison.OrdinalIgnoreCase))
                return false;
            datasetId = parsed.ToString("D");
            return true;
        }

        private static byte[] SerializeActivePlan(DotProbeActivePlan plan)
        {
            if (string.IsNullOrWhiteSpace(plan.UpdatedAt))
                plan.UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            var serializer = new DataContractJsonSerializer(typeof(DotProbeActivePlan));
            using (var stream = new MemoryStream())
            {
                serializer.WriteObject(stream, plan);
                byte[] bytes = stream.ToArray();
                if (bytes.Length >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf)
                    return bytes.Skip(3).ToArray();
                return bytes;
            }
        }

        private static DatasetManifestInfo ReadDatasetManifest(string manifestPath)
        {
            try
            {
                var info = new FileInfo(manifestPath);
                if (info.Length <= 0 || info.Length > 1024 * 1024)
                    return null;
                using (var stream = File.OpenRead(manifestPath))
                {
                    var serializer = new DataContractJsonSerializer(typeof(DatasetManifestInfo));
                    return serializer.ReadObject(stream) as DatasetManifestInfo;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                ex is SerializationException || ex is InvalidCastException || ex is FormatException ||
                ex is NotSupportedException || ex is InvalidOperationException || ex is ArgumentException ||
                ex is System.Xml.XmlException)
            {
                return null;
            }
        }

        private static string FormatAdbError((int ExitCode, string StdOut, string StdErr) result)
        {
            string message = $"{result.StdErr} {result.StdOut}".Trim();
            return string.IsNullOrWhiteSpace(message) ? $"ADB 退出码 {result.ExitCode}。" : message;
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
