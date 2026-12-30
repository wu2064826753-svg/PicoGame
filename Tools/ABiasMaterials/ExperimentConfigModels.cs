using System;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Xml;

namespace ABiasMaterials
{
    [DataContract]
    internal sealed class ExperimentRuntimeConfig
    {
        public const string FileName = "experiment_config.json";

        [DataMember(Name = "schemaVersion", Order = 0, IsRequired = true)] public int SchemaVersion { get; set; } = 1;
        [DataMember(Name = "enabled", Order = 1, IsRequired = true)] public bool Enabled { get; set; } = true;
        [DataMember(Name = "fixationPointTimeMs", Order = 2, IsRequired = true)] public int FixationPointTimeMs { get; set; } = 500;
        [DataMember(Name = "interval1MinMs", Order = 3, IsRequired = true)] public int Interval1MinMs { get; set; } = 200;
        [DataMember(Name = "interval1MaxMs", Order = 4, IsRequired = true)] public int Interval1MaxMs { get; set; } = 500;
        [DataMember(Name = "cueTimeMs", Order = 5, IsRequired = true)] public int CueTimeMs { get; set; } = 1000;
        [DataMember(Name = "interval2MinMs", Order = 6, IsRequired = true)] public int Interval2MinMs { get; set; } = 100;
        [DataMember(Name = "interval2MaxMs", Order = 7, IsRequired = true)] public int Interval2MaxMs { get; set; } = 2000;
        [DataMember(Name = "targetTimeMs", Order = 8, IsRequired = true)] public int TargetTimeMs { get; set; } = 1500;
        [DataMember(Name = "feedbackTimeMs", Order = 9, IsRequired = true)] public int FeedbackTimeMs { get; set; } = 500;
        [DataMember(Name = "reactionTimeMinMs", Order = 10, IsRequired = true)] public int ReactionTimeMinMs { get; set; } = 100;
        [DataMember(Name = "reactionTimeMaxMs", Order = 11, IsRequired = true)] public int ReactionTimeMaxMs { get; set; } = 3000;
        [DataMember(Name = "series", Order = 12, IsRequired = true)] public string Series { get; set; } = "DotProbe";
        [DataMember(Name = "exportSession", Order = 13, IsRequired = true)] public bool ExportSession { get; set; } = true;
        [DataMember(Name = "module", Order = 14, IsRequired = true)] public string Module { get; set; } = "";
        [DataMember(Name = "phase", Order = 15, IsRequired = true)] public string Phase { get; set; } = "";
        [DataMember(Name = "updatedAt", Order = 16, IsRequired = true)] public string UpdatedAt { get; set; } =
            DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

        public static ExperimentRuntimeConfig CreateDefaults() => new ExperimentRuntimeConfig();

        private static string CheckTime(string name, int value, int min = 0, int max = 30000)
        {
            return value < min || value > max ? $"{name}须填写 {min} 到 {max} 之间的整数（毫秒）。" : null;
        }

        public bool ValidateTiming(out string error)
        {
            error = CheckTime("注视点时长", FixationPointTimeMs)
                ?? CheckTime("间隔 1 下限", Interval1MinMs)
                ?? CheckTime("间隔 1 上限", Interval1MaxMs)
                ?? CheckTime("情绪面孔时长", CueTimeMs)
                ?? CheckTime("间隔 2 下限", Interval2MinMs)
                ?? CheckTime("间隔 2 上限", Interval2MaxMs)
                ?? CheckTime("目标作答时限", TargetTimeMs, 50, 60000)
                ?? CheckTime("反馈时长", FeedbackTimeMs);
            if (error == null && Interval1MinMs > Interval1MaxMs) error = "间隔 1 下限不能大于上限。";
            if (error == null && Interval2MinMs > Interval2MaxMs) error = "间隔 2 下限不能大于上限。";
            return error == null;
        }

        public bool Validate(out string error)
        {
            if (!ValidateTiming(out error)) return false;
            Series = Series?.Trim();
            error = CheckTime("最小有效 RT", ReactionTimeMinMs, 0, 60000)
                ?? CheckTime("最大有效 RT", ReactionTimeMaxMs, 50, 60000);
            if (error != null) return false;
            if (ReactionTimeMinMs > ReactionTimeMaxMs) error = "最小有效 RT 不能大于最大有效 RT。";
            else if (string.IsNullOrEmpty(Series)) error = "实验系列名不能为空，请填写名称或使用 DotProbe。";
            else if (Series.Length > 48) error = "实验系列名最多可填写 48 个字符。";
            else if (Series.IndexOfAny("/\\:*?\"<>|,".ToCharArray()) >= 0)
                error = "实验系列名不能包含 / \\ : * ? \" < > | 或英文逗号。";
            else if (Module != "" && Module != "前测" && Module != "训练" && Module != "后测")
                error = "实验模块请选择前测、训练、后测或留空。";
            else if (Phase != "" && Phase != "练习" && Phase != "正式")
                error = "实验阶段请选择练习、正式或留空。";
            else if (SchemaVersion != 1) error = "实验参数版本须为 1。";
            else if (!DateTime.TryParseExact(UpdatedAt, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out _)) error = "实验参数更新时间格式无效。";
            return error == null;
        }

        public string FormatTimelineSummary()
        {
            if (!ValidateTiming(out _)) return "请检查计时参数";
            int fixedMs = FixationPointTimeMs + CueTimeMs + TargetTimeMs + FeedbackTimeMs;
            return string.Format(CultureInfo.InvariantCulture, "单试次预计 {0:F2}s ~ {1:F2}s",
                (fixedMs + Interval1MinMs + Interval2MinMs) / 1000.0,
                (fixedMs + Interval1MaxMs + Interval2MaxMs) / 1000.0);
        }

        public byte[] SerializeUtf8NoBom()
        {
            if (!Validate(out string error)) throw new InvalidDataException(error);
            using (var stream = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(ExperimentRuntimeConfig)).WriteObject(stream, this);
                return stream.ToArray();
            }
        }

        public static bool TryLoad(string path, out ExperimentRuntimeConfig config)
        {
            config = null;
            try
            {
                using (var stream = File.OpenRead(path))
                {
                    var serializer = new DataContractJsonSerializer(typeof(ExperimentRuntimeConfig));
                    var loaded = serializer.ReadObject(stream) as ExperimentRuntimeConfig;
                    if (loaded == null || !loaded.Validate(out _)) return false;
                    config = loaded;
                    return true;
                }
            }
            catch (Exception ex) when (MaterialImporter.IsFileError(ex) || ex is SerializationException ||
                ex is XmlException || ex is FormatException || ex is OverflowException)
            {
                return false;
            }
        }
    }
}
