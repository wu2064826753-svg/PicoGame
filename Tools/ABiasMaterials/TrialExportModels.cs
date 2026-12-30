using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;

namespace ABiasMaterials
{
    [DataContract]
    internal sealed class SubjectRecord
    {
        [DataMember(Name = "uid")] public string SubjectUID { get; set; } = "";
        [DataMember(Name = "studentId")] public string StudentId { get; set; } = "";
        [DataMember(Name = "phone")] public string Phone { get; set; } = "";
        [DataMember(Name = "group")] public string Group { get; set; } = "";

        public string DisplayLabel
        {
            get
            {
                var parts = new[] { SubjectUID, StudentId, Group }
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .ToArray();
                return parts.Length == 0 ? "(未命名被试)" : string.Join(" / ", parts);
            }
        }
    }

    internal sealed class TrialFilterSettings
    {
        public bool UseRecordThresholds { get; set; } = true;
        public double CustomMinRtMs { get; set; } = 100.0;
        public double CustomMaxRtMs { get; set; } = 3000.0;
        public bool ExcludeTimeout { get; set; } = true;
        public bool EnforceTargetLimit { get; set; } = true;

        public string DescribeRule()
        {
            string range = UseRecordThresholds
                ? "沿用游戏记录自带变量 (MinRT_ms ~ MaxRT_ms)"
                : $"桌面自定义区间 ({CustomMinRtMs:0.#} ~ {CustomMaxRtMs:0.#} ms)";
            if (EnforceTargetLimit)
                range += " 且不超过目标作答时限 TargetLimit_ms";
            if (ExcludeTimeout)
                range += "，并剔除超时未作答";
            return range;
        }
    }

    [DataContract]
    internal sealed class SessionMetadataEntry
    {
        [DataMember(Name = "fileName")] public string FileName { get; set; } = "";
        [DataMember(Name = "sourceChannel")] public string SourceChannel { get; set; } = "本地";
        [DataMember(Name = "importedAt")] public string ImportedAt { get; set; } = "";
        [DataMember(Name = "subjectUid")] public string SubjectUID { get; set; } = "";
        [DataMember(Name = "studentId")] public string StudentId { get; set; } = "";
        [DataMember(Name = "phone")] public string Phone { get; set; } = "";
        [DataMember(Name = "group")] public string Group { get; set; } = "";
        [DataMember(Name = "module")] public string Module { get; set; } = "";
        [DataMember(Name = "phase")] public string Phase { get; set; } = "";
    }

    [DataContract]
    internal sealed class ExportWorkspaceMetadata
    {
        [DataMember(Name = "schemaVersion")] public int SchemaVersion { get; set; } = 1;
        [DataMember(Name = "roster")] public List<SubjectRecord> Roster { get; set; } = new List<SubjectRecord>();
        [DataMember(Name = "sessions")] public List<SessionMetadataEntry> Sessions { get; set; } = new List<SessionMetadataEntry>();
    }

    [DataContract]
    internal sealed class DotProbeActivePlan
    {
        [DataMember(Name = "schemaVersion")] public int SchemaVersion { get; set; } = 1;
        [DataMember(Name = "datasetId")] public string DatasetId { get; set; } = "";
        [DataMember(Name = "version")] public int Version { get; set; } = 1;
        [DataMember(Name = "orderMode")] public string OrderMode { get; set; } = "random";
        [DataMember(Name = "loopEnabled")] public bool LoopEnabled { get; set; } = true;
        [DataMember(Name = "loopCount")] public int LoopCount { get; set; } = 1;
        [DataMember(Name = "avoidAdjacentRepeat")] public bool AvoidAdjacentRepeat { get; set; } = true;
        [DataMember(Name = "seed")] public int Seed { get; set; } = 0;
        [DataMember(Name = "updatedAt")] public string UpdatedAt { get; set; } = "";
    }

    internal sealed class LocalDatasetEntry
    {
        public string DatasetId { get; set; } = "";
        public int Version { get; set; }
        public string ExperimentType { get; set; } = "";
        public int TrialCount { get; set; }
        public int ImageCount { get; set; }
        public string DirectoryPath { get; set; } = "";
        public string DisplayText
        {
            get
            {
                string typeLabel = string.Equals(ExperimentType, "dotProbe", StringComparison.OrdinalIgnoreCase) ? "点探测" :
                    string.Equals(ExperimentType, "visualSearch", StringComparison.OrdinalIgnoreCase) ? "视觉搜索" :
                    (string.IsNullOrWhiteSpace(ExperimentType) ? "材料包" : ExperimentType);
                return $"{typeLabel} · {DatasetId} · v{Version} · {TrialCount} 试次 / {ImageCount} 图";
            }
        }
    }

    internal sealed class TrialRecordRow
    {
        public int SourceLine { get; set; }
        public Dictionary<string, string> Values { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public bool IsValid { get; set; }
        public string FilterReason { get; set; } = "正常";
        public bool IsCorrect { get; set; }
        public bool IsTimeout { get; set; }
        public double? RtMs { get; set; }
        public double MinRtUsed { get; set; }
        public double MaxRtUsed { get; set; }

        public TrialRecordRow CopyForExport()
        {
            var copy = new TrialRecordRow { SourceLine = SourceLine };
            foreach (var pair in Values)
                copy.Values.Add(pair.Key, pair.Value);
            return copy;
        }

        public string Get(string key) => Values.TryGetValue(key, out string v) ? (v ?? "") : "";
    }

    internal sealed class ParsedTrialFile
    {
        public string FullPath { get; set; } = "";
        public string FileName { get; set; } = "";
        public long FileSize { get; set; }
        public DateTime LastWriteTime { get; set; }
        public string ExperimentMode { get; set; } = "点探测";
        public List<string> RawHeaders { get; } = new List<string>();
        public List<TrialRecordRow> Rows { get; } = new List<TrialRecordRow>();
        public string DetectedSeries { get; set; } = "";
        public string DetectedTimeUtc { get; set; } = "";
        public string FileSubjectUID { get; set; } = "";
        public string FileStudentId { get; set; } = "";
        public string FilePhone { get; set; } = "";
        public string FileGroup { get; set; } = "";
        public string FileModule { get; set; } = "";
        public string FilePhase { get; set; } = "";
    }

    internal sealed class TrialSessionItem : INotifyPropertyChanged
    {
        private bool isSelected = true;
        private string subjectUID = "";
        private string studentId = "";
        private string phone = "";
        private string group = "";
        private string module = "";
        private string phase = "";
        private string sourceChannel = "本地";
        private string syncBadge = "已加载";
        private int totalTrials;
        private int validTrials;
        private int timeoutTrials;
        private double validAccPercent;
        private double? meanValidRtMs;

        public TrialSessionItem(ParsedTrialFile parsed)
        {
            Parsed = parsed;
            FileName = parsed.FileName;
            FullPath = parsed.FullPath;
            ExperimentMode = parsed.ExperimentMode;
            Series = parsed.DetectedSeries;
            RecordedTime = FormatDisplayTime(parsed.DetectedTimeUtc, parsed.LastWriteTime);
            subjectUID = parsed.FileSubjectUID;
            studentId = parsed.FileStudentId;
            phone = parsed.FilePhone;
            group = parsed.FileGroup;
            module = parsed.FileModule;
            phase = parsed.FilePhase;
        }

        public event PropertyChangedEventHandler PropertyChanged;

        public ParsedTrialFile Parsed { get; }
        public string FileName { get; }
        public string FullPath { get; }
        public string ExperimentMode { get; }
        public string Series { get; }
        public string RecordedTime { get; }

        public bool IsSelected
        {
            get => isSelected;
            set { if (isSelected != value) { isSelected = value; Notify(); } }
        }

        public string SourceChannel
        {
            get => sourceChannel;
            set { if (sourceChannel != value) { sourceChannel = value; Notify(); } }
        }

        public string SyncBadge
        {
            get => syncBadge;
            set { if (syncBadge != value) { syncBadge = value; Notify(); } }
        }

        public string SubjectUID
        {
            get => subjectUID;
            set { if (subjectUID != (value ?? "")) { subjectUID = value ?? ""; Notify(); } }
        }

        public string StudentId
        {
            get => studentId;
            set { if (studentId != (value ?? "")) { studentId = value ?? ""; Notify(); } }
        }

        public string Phone
        {
            get => phone;
            set { if (phone != (value ?? "")) { phone = value ?? ""; Notify(); } }
        }

        public string Group
        {
            get => group;
            set { if (group != (value ?? "")) { group = value ?? ""; Notify(); } }
        }

        public string Module
        {
            get => module;
            set { if (module != (value ?? "")) { module = value ?? ""; Notify(); } }
        }

        public string Phase
        {
            get => phase;
            set { if (phase != (value ?? "")) { phase = value ?? ""; Notify(); } }
        }

        public int TotalTrials
        {
            get => totalTrials;
            private set { if (totalTrials != value) { totalTrials = value; Notify(); Notify(nameof(ExcludeRateText)); } }
        }

        public int ValidTrials
        {
            get => validTrials;
            private set { if (validTrials != value) { validTrials = value; Notify(); Notify(nameof(ValidAccText)); Notify(nameof(ExcludeRateText)); } }
        }

        public int TimeoutTrials
        {
            get => timeoutTrials;
            private set { if (timeoutTrials != value) { timeoutTrials = value; Notify(); } }
        }

        public double ValidAccPercent
        {
            get => validAccPercent;
            private set { if (Math.Abs(validAccPercent - value) > 1e-6) { validAccPercent = value; Notify(); Notify(nameof(ValidAccText)); } }
        }

        public double? MeanValidRtMs
        {
            get => meanValidRtMs;
            private set { if (meanValidRtMs != value) { meanValidRtMs = value; Notify(); Notify(nameof(MeanValidRtText)); } }
        }

        public int ExcludedTrials => Math.Max(0, TotalTrials - ValidTrials);
        public string ExcludeRateText => TotalTrials == 0 ? "0%" : $"{ExcludedTrials} ({ExcludedTrials * 100.0 / TotalTrials:0.0}%)";
        public string ValidAccText => ValidTrials == 0 ? "-" : $"{ValidAccPercent:0.0}%";
        public string MeanValidRtText => MeanValidRtMs.HasValue ? $"{MeanValidRtMs.Value:0.0}" : "-";

        public bool HasSubjectBinding => !string.IsNullOrWhiteSpace(SubjectUID) ||
            !string.IsNullOrWhiteSpace(StudentId) || !string.IsNullOrWhiteSpace(Phone) ||
            !string.IsNullOrWhiteSpace(Group);

        // New rows isolate filter results. Raw values are populated only during CSV parsing.
        public TrialSessionItem CreateExportSnapshot(TrialFilterSettings filter)
        {
            var copy = new ParsedTrialFile
            {
                FileName = FileName, FullPath = FullPath, ExperimentMode = ExperimentMode,
                DetectedSeries = Series, LastWriteTime = Parsed.LastWriteTime, DetectedTimeUtc = Parsed.DetectedTimeUtc
            };
            copy.RawHeaders.AddRange(Parsed.RawHeaders);
            foreach (var row in Parsed.Rows)
                copy.Rows.Add(row.CopyForExport());
            var snapshot = new TrialSessionItem(copy)
            {
                SubjectUID = SubjectUID, StudentId = StudentId, Phone = Phone, Group = Group,
                Module = Module, Phase = Phase, SourceChannel = SourceChannel
            };
            snapshot.Recalculate(filter);
            return snapshot;
        }

        public void ApplySubject(SubjectRecord subject)
        {
            if (subject == null) return;
            SubjectUID = subject.SubjectUID;
            StudentId = subject.StudentId;
            Phone = subject.Phone;
            Group = subject.Group;
        }

        public void Recalculate(TrialFilterSettings filter)
        {
            TrialCsvReader.EvaluateFilter(Parsed, filter);
            TotalTrials = Parsed.Rows.Count;
            var validRows = Parsed.Rows.Where(r => r.IsValid).ToList();
            ValidTrials = validRows.Count;
            TimeoutTrials = Parsed.Rows.Count(r => r.IsTimeout);
            ValidAccPercent = validRows.Count == 0 ? 0.0 : validRows.Count(r => r.IsCorrect) * 100.0 / validRows.Count;
            var rtValues = validRows.Where(r => r.RtMs.HasValue).Select(r => r.RtMs.Value).ToList();
            MeanValidRtMs = rtValues.Count == 0 ? (double?)null : rtValues.Average();
        }

        public SessionMetadataEntry ToMetadata()
        {
            return new SessionMetadataEntry
            {
                FileName = FileName,
                SourceChannel = SourceChannel,
                ImportedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                SubjectUID = SubjectUID,
                StudentId = StudentId,
                Phone = Phone,
                Group = Group,
                Module = Module,
                Phase = Phase
            };
        }

        public void ApplyMetadata(SessionMetadataEntry meta)
        {
            if (meta == null) return;
            if (!string.IsNullOrWhiteSpace(meta.SourceChannel)) SourceChannel = meta.SourceChannel;
            if (!string.IsNullOrWhiteSpace(meta.SubjectUID)) SubjectUID = meta.SubjectUID;
            if (!string.IsNullOrWhiteSpace(meta.StudentId)) StudentId = meta.StudentId;
            if (!string.IsNullOrWhiteSpace(meta.Phone)) Phone = meta.Phone;
            if (!string.IsNullOrWhiteSpace(meta.Group)) Group = meta.Group;
            if (!string.IsNullOrWhiteSpace(meta.Module)) Module = meta.Module;
            if (!string.IsNullOrWhiteSpace(meta.Phase)) Phase = meta.Phase;
        }

        private static string FormatDisplayTime(string isoUtc, DateTime fallbackLocal)
        {
            if (!string.IsNullOrWhiteSpace(isoUtc) &&
                DateTimeOffset.TryParse(isoUtc, null, System.Globalization.DateTimeStyles.RoundtripKind, out var dto))
            {
                return dto.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
            }
            return fallbackLocal.ToString("yyyy-MM-dd HH:mm:ss");
        }

        private void Notify([CallerMemberName] string name = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }

    internal sealed class FieldGuideEntry
    {
        public FieldGuideEntry(string rawKey, string chineseLabel, string source, string note, bool isNumeric = false)
        {
            RawKey = rawKey;
            ChineseLabel = chineseLabel;
            Source = source;
            Note = note;
            IsNumeric = isNumeric;
        }

        public string RawKey { get; }
        public string ChineseLabel { get; }
        public string Source { get; }
        public string Note { get; }
        public bool IsNumeric { get; }
    }

    internal static class TrialFieldCatalog
    {
        private static readonly Dictionary<string, FieldGuideEntry> BuiltIn = new Dictionary<string, FieldGuideEntry>(StringComparer.OrdinalIgnoreCase)
        {
            ["SourceFile"] = new FieldGuideEntry("SourceFile", "原始文件名", "导出工具", "对应 PICO 头显保存的原始 CSV 文件名，用于溯源与去重。"),
            ["SubjectUID"] = new FieldGuideEntry("SubjectUID", "被试编号（UID）", "电脑端对齐 / 头显记录", "被试唯一编号，可在桌面导出工具导入名单后一键对齐。"),
            ["StudentId"] = new FieldGuideEntry("StudentId", "学号", "电脑端对齐 / 头显记录", "被试学号，可在桌面导出工具导入名单后一键对齐或补录。"),
            ["Phone"] = new FieldGuideEntry("Phone", "电话号码", "电脑端对齐 / 头显记录", "被试联系电话，仅本地离线存储与导出。"),
            ["Group"] = new FieldGuideEntry("Group", "组别", "电脑端对齐 / 头显记录", "实验组别（如实验组/对照组）。"),
            ["Module"] = new FieldGuideEntry("Module", "实验模块", "电脑端对齐 / 头显记录", "所属环节：前测（PreTest）、训练（Train）或后测（PostTest）。"),
            ["Phase"] = new FieldGuideEntry("Phase", "实验阶段", "电脑端对齐 / 头显记录", "练习阶段（Practice）或正式阶段（Formal）。规范要求分开导出。"),
            ["TimeUTC"] = new FieldGuideEntry("TimeUTC", "反馈记录时间（UTC）", "头显系统时钟", "进入反馈阶段写入 CSV 时的 UTC 时间，北京时间需加 8 小时。"),
            ["Series"] = new FieldGuideEntry("Series", "实验标签", "Series", "蓝图实例配置的实验标签（如 DotProbe、VisualSearch）。"),
            ["Trial"] = new FieldGuideEntry("Trial", "试次序号", "CurrentTrialIndex", "当前场次内按执行顺序递增的试次编号。", true),
            ["LeftImage"] = new FieldGuideEntry("LeftImage", "左侧图片路径", "LeftPhotoTexture / 控制表", "左侧电子屏呈现的刺激图片相对路径或 UE 纹理路径。"),
            ["RightImage"] = new FieldGuideEntry("RightImage", "右侧图片路径", "RightPhotoTexture / 控制表", "右侧电子屏呈现的刺激图片相对路径或 UE 纹理路径。"),
            ["TopLeftImage"] = new FieldGuideEntry("TopLeftImage", "左上图片路径", "视觉搜索控制表", "4 图搜索模式左上位置图片路径。"),
            ["TopRightImage"] = new FieldGuideEntry("TopRightImage", "右上图片路径", "视觉搜索控制表", "4 图搜索模式右上位置图片路径。"),
            ["BottomLeftImage"] = new FieldGuideEntry("BottomLeftImage", "左下图片路径", "视觉搜索控制表", "4 图搜索模式左下位置图片路径。"),
            ["BottomRightImage"] = new FieldGuideEntry("BottomRightImage", "右下图片路径", "视觉搜索控制表", "4 图搜索模式右下位置图片路径。"),
            ["Target"] = new FieldGuideEntry("Target", "靶点位置", "TargetPosition", "点探测为 Left/Right（对应 1/2）；4 图搜索为 TopLeft/TopRight/BottomLeft/BottomRight（1~4）。"),
            ["ControlCsvLine"] = new FieldGuideEntry("ControlCsvLine", "控制表原行号", "ABiasDotProbeDataset", "该试次在控制表 trials.csv 中的物理行号（含表头从第 2 行起），用于核对洗牌后的实际出题顺序。", true),
            ["OrderMode"] = new FieldGuideEntry("OrderMode", "出题读取模式", "active_plan.json / 控制面板", "random 表示分轮无放回洗牌随机读取，sequential 表示顺序读取。"),
            ["RandomSeed"] = new FieldGuideEntry("RandomSeed", "随机洗牌种子", "ABiasDotProbeDataset", "本场实验分轮洗牌所使用的随机种子，可用于完整复现出题顺序。", true),
            ["TargetCongruent"] = new FieldGuideEntry("TargetCongruent", "靶点同侧/异侧（1/0）", "控制表与靶点比对", "靶点与情绪面孔同侧记 1，异侧记 0；未使用含情绪位置控制表时留空。", true),
            ["RESP"] = new FieldGuideEntry("RESP", "玩家实际按键（RESP）", "ResponsePosition", "目标作答窗口内首次受理的按键位置；未作答记 None。重复按键不覆盖首次选择。"),
            ["RT_ms"] = new FieldGuideEntry("RT_ms", "反应时间（RT，毫秒）", "ResponseTime - TargetStartTime", "从靶点可见/线索呈现到首次受理按键的游戏实时时钟差，单位毫秒；未作答留空。", true),
            ["TargetOnsetUTC"] = new FieldGuideEntry("TargetOnsetUTC", "靶点出现时间戳（UTC）", "ProbeTimingLibrary", "首次检测到靶点躯干中心无遮挡时的 UTC 精确时间戳。"),
            ["ResponseUTC"] = new FieldGuideEntry("ResponseUTC", "按下按键时间戳（UTC）", "TargetOnsetUTC + RT_ms", "根据靶点出现时刻与 RT_ms 计算的首次按键 UTC 时间戳；未作答留空。"),
            ["ACC"] = new FieldGuideEntry("ACC", "反应正确性（ACC）", "RESP 与 Target", "已作答且与靶点位置一致记 1，选错或未作答记 0。", true),
            ["Timeout"] = new FieldGuideEntry("Timeout", "是否超时", "IsResponded", "规定作答时间内未按键记 1，已作答记 0。", true),
            ["ValidRT"] = new FieldGuideEntry("ValidRT", "头显原始有效性（ValidRT）", "头显记录", "头显写入的有效性标记。", true),
            ["OriginalValidRT"] = new FieldGuideEntry("OriginalValidRT", "头显原始有效性（OriginalValidRT）", "头显记录", "保留 CSV 中的 ValidRT 原值。"),
            ["DesktopValidRT"] = new FieldGuideEntry("DesktopValidRT", "桌面有效性（DesktopValidRT）", "桌面端", "通过本次筛选记 1，否则记 0。", true),
            ["AppliedMinRT_ms"] = new FieldGuideEntry("AppliedMinRT_ms", "实际最小 RT（毫秒）", "桌面端", "本试次采用的有效区间下限。", true),
            ["AppliedMaxRT_ms"] = new FieldGuideEntry("AppliedMaxRT_ms", "实际最大 RT（毫秒）", "桌面端", "本试次采用的有效区间上限，另按设置检查目标时限。", true),
            ["FilterReason"] = new FieldGuideEntry("FilterReason", "异常剔除状态", "桌面端可调筛选规则", "标记为「正常」或具体剔除原因（超时未作答 / 过快 / 过慢 / 超目标时限）。"),
            ["Fixation_ms"] = new FieldGuideEntry("Fixation_ms", "注视点设定时长（毫秒）", "FixationPointTime", "该试次注视点阶段的计划时长。", true),
            ["Interval1_ms"] = new FieldGuideEntry("Interval1_ms", "间隔1设定时长（毫秒）", "Interval1Ms", "注视点之后、线索图片之前的随机间隔时长。", true),
            ["Interval3_ms"] = new FieldGuideEntry("Interval3_ms", "间隔3设定时长（毫秒）", "Interval3Ms", "搜索范式注视点后的随机间隔时长。", true),
            ["Cue_ms"] = new FieldGuideEntry("Cue_ms", "线索图片设定时长（毫秒）", "CueTime", "线索图片呈现的计划时长。", true),
            ["Interval2_ms"] = new FieldGuideEntry("Interval2_ms", "间隔2设定时长（毫秒）", "Interval2Ms", "线索消失后、开门前的间隔时长。", true),
            ["TargetLimit_ms"] = new FieldGuideEntry("TargetLimit_ms", "目标作答时限（毫秒）", "TargetTime", "靶点可见后允许作答的最大时限。", true),
            ["Feedback_ms"] = new FieldGuideEntry("Feedback_ms", "反馈设定时长（毫秒）", "FeedbackTime", "反馈阶段的计划时长，不计入 RT。", true),
            ["MinRT_ms"] = new FieldGuideEntry("MinRT_ms", "游戏变量最小有效RT（毫秒）", "ReactionTimeMsMin", "UE 蓝图设置的最小有效反应时下限变量。", true),
            ["MaxRT_ms"] = new FieldGuideEntry("MaxRT_ms", "游戏变量最大有效RT（毫秒）", "ReactionTimeMsMax", "UE 蓝图设置的最大有效反应时上限变量。", true),
            ["RTOrigin"] = new FieldGuideEntry("RTOrigin", "反应计时起点", "IsProbeChestVisible", "ChestVisible 表示从敌人躯干中心首次无遮挡起算；旧版无此列从开门起算。"),
            ["EyeGazeData"] = new FieldGuideEntry("EyeGazeData", "眼动数据（预留接口）", "OpenXR EyeTracker", "按规范预留的眼动记录扩展列，后续接入眼动仪时自动填充。")
        };

        public static FieldGuideEntry Describe(string rawKey)
        {
            if (rawKey.StartsWith("Raw.", StringComparison.OrdinalIgnoreCase))
                return new FieldGuideEntry(rawKey, "头显原始列（" + rawKey.Substring(4) + "）", "头显记录",
                    "保留 CSV 每一行的原值，便于核对桌面绑定和重新筛选结果。");
            if (BuiltIn.TryGetValue(rawKey, out var entry))
                return entry;
            return new FieldGuideEntry(rawKey, rawKey, "控制表原始列（D-J / F-I 透传）",
                "直接从对应试次的实验控制表（control list）原样透传导出，用于后续实验条件分组与统计分析。", false);
        }

        public static bool IsNumericColumn(string rawKey)
        {
            return BuiltIn.TryGetValue(rawKey, out var entry) && entry.IsNumeric;
        }
    }
}
