using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace ABiasMaterials
{
    /// <summary>
    /// Persists desktop UI preferences as UTF-8 (no BOM) JSON under %LocalAppData%\ABiasMaterials.
    /// Loading failures silently fall back to defaults; saves use temp-file atomic replacement.
    /// </summary>
    [DataContract]
    internal sealed class AppPreferences
    {
        private static readonly object SaveLock = new object();

        [DataMember(Name = "orderMode")] public string OrderMode { get; set; } = "random";
        [DataMember(Name = "loopEnabled")] public bool LoopEnabled { get; set; } = true;
        [DataMember(Name = "loopCount")] public int LoopCount { get; set; } = 1;
        [DataMember(Name = "avoidAdjacentRepeat")] public bool AvoidAdjacentRepeat { get; set; } = true;
        [DataMember(Name = "seed")] public int Seed { get; set; } = 0;

        [DataMember(Name = "wirelessAutoStart")] public bool WirelessAutoStart { get; set; } = false;
        [DataMember(Name = "requirePairCode")] public bool RequirePairCode { get; set; } = true;
        [DataMember(Name = "pairCode")] public string PairCode { get; set; } = "";
        [DataMember(Name = "lastWirelessIp")] public string LastWirelessIp { get; set; } = "";

        [DataMember(Name = "useRecordThresholds")] public bool UseRecordThresholds { get; set; } = true;
        [DataMember(Name = "customMinRtMs")] public double CustomMinRtMs { get; set; } = 100.0;
        [DataMember(Name = "customMaxRtMs")] public double CustomMaxRtMs { get; set; } = 3000.0;
        [DataMember(Name = "excludeTimeout")] public bool ExcludeTimeout { get; set; } = true;
        [DataMember(Name = "enforceTargetLimit")] public bool EnforceTargetLimit { get; set; } = true;

        [DataMember(Name = "lastPushedDeviceSerial")] public string LastPushedDeviceSerial { get; set; } = "";
        [DataMember(Name = "lastPushedDatasetId")] public string LastPushedDatasetId { get; set; } = "";
        [DataMember(Name = "lastPushedDatasetVersion")] public int LastPushedDatasetVersion { get; set; } = 0;

        public static string PreferencesPath
        {
            get
            {
                string folder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ABiasMaterials");
                return Path.Combine(folder, "app_preferences.json");
            }
        }

        public static AppPreferences Load()
        {
            AppPreferences preferences = null;
            try
            {
                string path = PreferencesPath;
                if (File.Exists(path))
                {
                    using (var stream = File.OpenRead(path))
                    {
                        var serializer = new DataContractJsonSerializer(typeof(AppPreferences));
                        preferences = serializer.ReadObject(stream) as AppPreferences;
                    }
                }
            }
            catch (Exception)
            {
                // Corrupt or unavailable preference files silently fall back to defaults.
                preferences = null;
            }

            if (preferences == null)
            {
                preferences = new AppPreferences();
                preferences.Normalize();
                EnsurePairCode(preferences);
                preferences.Save();
                return preferences;
            }

            preferences.Normalize();
            if (EnsurePairCode(preferences))
                preferences.Save();
            return preferences;
        }

        [OnDeserializing]
        private void OnDeserializing(StreamingContext context)
        {
            OrderMode = "random";
            LoopEnabled = true;
            LoopCount = 1;
            AvoidAdjacentRepeat = true;
            Seed = 0;
            WirelessAutoStart = false;
            RequirePairCode = true;
            PairCode = "";
            LastWirelessIp = "";
            UseRecordThresholds = true;
            CustomMinRtMs = 100.0;
            CustomMaxRtMs = 3000.0;
            ExcludeTimeout = true;
            EnforceTargetLimit = true;
            LastPushedDeviceSerial = "";
            LastPushedDatasetId = "";
            LastPushedDatasetVersion = 0;
        }

        private void Normalize()
        {
            OrderMode = string.Equals(OrderMode, "sequential", StringComparison.OrdinalIgnoreCase)
                ? "sequential" : "random";
            if (LoopCount < 1) LoopCount = 1;
            else if (LoopCount > 100) LoopCount = 100;
            if (Seed < 0) Seed = 0;

            PairCode = (PairCode ?? "").Trim();
            LastWirelessIp = (LastWirelessIp ?? "").Trim();
            LastPushedDeviceSerial = (LastPushedDeviceSerial ?? "").Trim();
            LastPushedDatasetId = (LastPushedDatasetId ?? "").Trim();
            if (LastPushedDatasetVersion < 0) LastPushedDatasetVersion = 0;

            if (double.IsNaN(CustomMinRtMs) || double.IsInfinity(CustomMinRtMs) || CustomMinRtMs < 0)
                CustomMinRtMs = 100.0;
            if (double.IsNaN(CustomMaxRtMs) || double.IsInfinity(CustomMaxRtMs) || CustomMaxRtMs < 0)
                CustomMaxRtMs = 3000.0;
            if (CustomMaxRtMs < CustomMinRtMs)
            {
                double swap = CustomMinRtMs;
                CustomMinRtMs = CustomMaxRtMs;
                CustomMaxRtMs = swap;
            }
        }

        private static bool EnsurePairCode(AppPreferences preferences)
        {
            if (IsValidPairCode(preferences.PairCode))
                return false;
            preferences.PairCode = WirelessReceiverServer.GenerateRandomPairCode();
            return true;
        }

        private static bool IsValidPairCode(string code)
        {
            if (string.IsNullOrWhiteSpace(code) || code.Length > 8)
                return false;
            foreach (char ch in code)
            {
                if (ch < '0' || ch > '9')
                    return false;
            }
            return true;
        }

        public void Save()
        {
            lock (SaveLock)
            {
                string tempPath = null;
                try
                {
                    string path = PreferencesPath;
                    string directory = Path.GetDirectoryName(path);
                    if (!string.IsNullOrWhiteSpace(directory))
                        Directory.CreateDirectory(directory);

                    var serializer = new DataContractJsonSerializer(typeof(AppPreferences));
                    using (var stream = new MemoryStream())
                    {
                        serializer.WriteObject(stream, this);
                        byte[] bytes = stream.ToArray();
                        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                        {
                            byte[] stripped = new byte[bytes.Length - 3];
                            Buffer.BlockCopy(bytes, 3, stripped, 0, stripped.Length);
                            bytes = stripped;
                        }
                        tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                        File.WriteAllBytes(tempPath, bytes);
                        if (File.Exists(path))
                            File.Replace(tempPath, path, null);
                        else
                            File.Move(tempPath, path);
                        tempPath = null;
                    }
                }
                catch (Exception)
                {
                    // UI preferences are best-effort and must never interrupt the main workflow.
                }
                finally
                {
                    if (!string.IsNullOrEmpty(tempPath))
                    {
                        try { if (File.Exists(tempPath)) File.Delete(tempPath); }
                        catch { }
                    }
                }
            }
        }
    }
}
