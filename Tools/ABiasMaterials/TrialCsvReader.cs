using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace ABiasMaterials
{
    internal static class TrialCsvReader
    {
        private const int MaxTrialCsvBytes = 32 * 1024 * 1024;

        public static ParsedTrialFile ReadFile(string path)
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length <= 0 || info.Length > MaxTrialCsvBytes)
                throw new InvalidDataException($"实验数据文件无效或超出 32 MiB 上限：{path}");

            byte[] bytes = File.ReadAllBytes(path);
            string text = DecodeCsvText(bytes);
            var records = ParseRecords(text);
            if (records.Count < 2)
                throw new InvalidDataException($"文件中没有有效试次数据：{Path.GetFileName(path)}");

            string[] headers = records[0].Cells.Select(h => h.Trim()).ToArray();
            var headerSet = new HashSet<string>(headers, StringComparer.OrdinalIgnoreCase);
            if (!headerSet.Contains("RT_ms") || !headerSet.Contains("Trial") || !headerSet.Contains("RESP") || !headerSet.Contains("ACC"))
                throw new InvalidDataException($"缺少核心试次列（Trial / RESP / ACC / RT_ms）：{Path.GetFileName(path)}");

            var parsed = new ParsedTrialFile
            {
                FullPath = Path.GetFullPath(path),
                FileName = Path.GetFileName(path),
                FileSize = info.Length,
                LastWriteTime = info.LastWriteTime,
                ExperimentMode = headerSet.Contains("TopLeftImage") ? "视觉搜索(4图)" : "点探测(2图)"
            };
            parsed.RawHeaders.AddRange(headers);

            for (int r = 1; r < records.Count; r++)
            {
                var rec = records[r];
                var row = new TrialRecordRow { SourceLine = rec.Line };
                for (int c = 0; c < headers.Length; c++)
                    row.Values.Add(headers[c], rec.Cells[c]);
                ReadFlag(row, "ACC");
                if (headerSet.Contains("Timeout")) ReadFlag(row, "Timeout");
                parsed.Rows.Add(row);
            }

            if (parsed.Rows.Count == 0)
                throw new InvalidDataException($"文件只有表头，没有试次记录：{Path.GetFileName(path)}");

            var first = parsed.Rows[0];
            parsed.DetectedSeries = FirstNonEmpty(parsed.Rows, "Series");
            parsed.DetectedTimeUtc = first.Get("TimeUTC");
            parsed.FileSubjectUID = FirstNonEmpty(parsed.Rows, "SubjectUID");
            parsed.FileStudentId = FirstNonEmpty(parsed.Rows, "StudentId");
            parsed.FilePhone = FirstNonEmpty(parsed.Rows, "Phone");
            parsed.FileGroup = FirstNonEmpty(parsed.Rows, "Group");
            parsed.FileModule = FirstNonEmpty(parsed.Rows, "Module");
            parsed.FilePhase = FirstNonEmpty(parsed.Rows, "Phase");

            // Infer module/phase from Series or filename when explicit columns are blank.
            InferStageIfBlank(parsed);
            return parsed;
        }

        public static void EvaluateFilter(ParsedTrialFile parsed, TrialFilterSettings filter)
        {
            if (parsed == null) return;
            filter = filter ?? new TrialFilterSettings();

            ValidateThresholds(filter.CustomMinRtMs, filter.CustomMaxRtMs);
            foreach (var row in parsed.Rows)
            {
                string resp = row.Get("RESP").Trim();
                bool timeout = row.Values.ContainsKey("Timeout")
                    ? ReadFlag(row, "Timeout")
                    : string.IsNullOrEmpty(resp) || resp.Equals("None", StringComparison.OrdinalIgnoreCase);
                double? rt = ParseDouble(row.Get("RT_ms"));
                double? recMin = ParseDouble(row.Get("MinRT_ms"));
                double? recMax = ParseDouble(row.Get("MaxRT_ms"));
                double? targetLimit = ParseDouble(row.Get("TargetLimit_ms"));
                double minRt = filter.UseRecordThresholds && recMin.HasValue ? recMin.Value : filter.CustomMinRtMs;
                double maxRt = filter.UseRecordThresholds && recMax.HasValue ? recMax.Value : filter.CustomMaxRtMs;
                bool badThreshold = filter.UseRecordThresholds &&
                    ((!recMin.HasValue && !string.IsNullOrWhiteSpace(row.Get("MinRT_ms"))) ||
                     (!recMax.HasValue && !string.IsNullOrWhiteSpace(row.Get("MaxRT_ms"))));

                row.IsTimeout = timeout;
                row.RtMs = rt;
                row.IsCorrect = ReadFlag(row, "ACC");
                row.MinRtUsed = minRt;
                row.MaxRtUsed = maxRt;

                row.IsValid = false;
                if (timeout && filter.ExcludeTimeout)
                    row.FilterReason = "超时未作答";
                else if (string.IsNullOrWhiteSpace(row.Get("RT_ms")))
                    row.FilterReason = "缺失 RT";
                else if (!rt.HasValue || rt.Value < 0)
                    row.FilterReason = "RT 数值异常";
                else if (badThreshold || minRt < 0 || maxRt < minRt)
                    row.FilterReason = "记录的 RT 阈值无效";
                else if (filter.EnforceTargetLimit && !string.IsNullOrWhiteSpace(row.Get("TargetLimit_ms")) &&
                         (!targetLimit.HasValue || targetLimit.Value < 0))
                    row.FilterReason = "头显记录的作答时限无效";
                else if (rt.Value < minRt)
                {
                    row.FilterReason = $"过快 (<{minRt:0.#}ms)";
                }
                else if (rt.Value > maxRt)
                {
                    row.FilterReason = $"过慢 (>{maxRt:0.#}ms)";
                }
                else if (filter.EnforceTargetLimit && targetLimit.HasValue && targetLimit.Value > 0 && rt.Value > targetLimit.Value)
                {
                    row.FilterReason = $"超作答时限 (>{targetLimit.Value:0.#}ms)";
                }
                else
                {
                    row.IsValid = true;
                    row.FilterReason = "正常";
                }
            }
        }

        private static void InferStageIfBlank(ParsedTrialFile parsed)
        {
            string probe = (parsed.DetectedSeries + " " + parsed.FileName).ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(parsed.FileModule))
            {
                if (probe.Contains("pre") || probe.Contains("前测")) parsed.FileModule = "前测";
                else if (probe.Contains("post") || probe.Contains("后测")) parsed.FileModule = "后测";
                else if (probe.Contains("train") || probe.Contains("search") || probe.Contains("训练")) parsed.FileModule = "训练";
            }
            if (string.IsNullOrWhiteSpace(parsed.FilePhase))
            {
                if (probe.Contains("practice") || probe.Contains("练习")) parsed.FilePhase = "练习";
                else if (probe.Contains("formal") || probe.Contains("正式")) parsed.FilePhase = "正式";
            }
        }

        private static string FirstNonEmpty(List<TrialRecordRow> rows, string key)
        {
            foreach (var r in rows)
            {
                string val = r.Get(key).Trim();
                if (!string.IsNullOrEmpty(val)) return val;
            }
            return "";
        }

        public static double? ParseDouble(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            if (double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) &&
                !double.IsNaN(v) && !double.IsInfinity(v))
                return v;
            return null;
        }

        public static void ValidateThresholds(double min, double max)
        {
            if (double.IsNaN(min) || double.IsInfinity(min) || double.IsNaN(max) ||
                double.IsInfinity(max) || min < 0 || max < 0)
                throw new ArgumentException("RT 下限和上限必须是有限的非负数（毫秒）。");
            if (max < min)
                throw new ArgumentException("RT 上限必须大于或等于下限。");
        }

        private static bool ReadFlag(TrialRecordRow row, string key)
        {
            string value = row.Get(key);
            if (value == "0") return false;
            if (value == "1") return true;
            throw new InvalidDataException($"第 {row.SourceLine} 行的 {key} 只能为 0 或 1。");
        }

        internal static string DecodeCsvText(byte[] bytes)
        {
            int start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            try
            {
                return new UTF8Encoding(false, true).GetString(bytes, start, bytes.Length - start);
            }
            catch (DecoderFallbackException)
            {
                // Fallback to GB18030 for Excel-saved Chinese CSV rosters.
                return Encoding.GetEncoding(54936).GetString(bytes);
            }
        }

        internal sealed class RawRecord
        {
            public RawRecord(int line, string[] cells) { Line = line; Cells = cells; }
            public int Line { get; }
            public string[] Cells { get; }
        }

        internal static List<RawRecord> ParseRecords(string text)
        {
            var output = new List<RawRecord>();
            var cells = new List<string>();
            var field = new StringBuilder();
            bool inQuotes = false;
            bool afterQuote = false;
            bool quotedField = false;
            int line = 1;
            int recordLine = 1;

            void EndField()
            {
                cells.Add(field.ToString());
                field.Clear();
                afterQuote = false;
            }
            void EndRecord()
            {
                EndField();
                if (cells.Count == 1 && cells[0].Length == 0 && !quotedField)
                    throw new InvalidDataException($"第 {recordLine} 行为空，请删除空行。");
                if (output.Count > 0 && cells.Count != output[0].Cells.Length)
                    throw new InvalidDataException($"第 {recordLine} 行有 {cells.Count} 列，表头有 {output[0].Cells.Length} 列。");
                output.Add(new RawRecord(recordLine, cells.ToArray()));
                quotedField = false;
                cells.Clear();
                recordLine = line + 1;
            }

            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                bool nl = ch == '\r' || ch == '\n';
                if (inQuotes)
                {
                    if (ch == '"') { inQuotes = false; afterQuote = true; }
                    else
                    {
                        field.Append(ch);
                        if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') field.Append('\n');
                    }
                }
                else if (nl) EndRecord();
                else if (ch == ',') EndField();
                else if (ch == '"' && afterQuote) { field.Append('"'); inQuotes = true; afterQuote = false; }
                else if (afterQuote) throw new InvalidDataException($"第 {line} 行结束引号后有非法字符。");
                else if (ch == '"' && field.Length == 0) { inQuotes = true; quotedField = true; }
                else if (ch == '"') throw new InvalidDataException($"第 {line} 行未加引号的字段中出现引号。");
                else { field.Append(ch); afterQuote = false; }

                if (nl)
                {
                    if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                    line++;
                }
            }
            if (inQuotes) throw new InvalidDataException($"第 {recordLine} 行开始的引号未闭合。");
            if (cells.Count > 0 || field.Length > 0 || afterQuote) EndRecord();
            if (output.Count > 0)
            {
                var headers = output[0].Cells.Select(h => h.Trim()).ToArray();
                if (headers.Any(string.IsNullOrWhiteSpace) ||
                    headers.Distinct(StringComparer.OrdinalIgnoreCase).Count() != headers.Length)
                    throw new InvalidDataException("CSV 表头包含空列名或重复列名。");
            }
            return output;
        }
    }
}
