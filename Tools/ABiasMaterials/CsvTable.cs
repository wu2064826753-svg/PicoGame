using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace ABiasMaterials
{
    internal sealed class CsvRow
    {
        public CsvRow(int line, string[] cells)
        {
            Line = line;
            Cells = cells;
        }

        public int Line { get; }
        public string[] Cells { get; }
        public List<ImageReference> Images { get; } = new List<ImageReference>();
    }

    internal sealed class ImageReference
    {
        public ImageReference(string path, int line, int column)
        {
            Path = path;
            Line = line;
            Column = column;
        }

        public string Path { get; }
        public int Line { get; }
        public int Column { get; }
        public string Location => $"第 {Line} 行，第 {Column} 列";
    }

    internal sealed class CsvTable
    {
        private static readonly string[] DotProbe = { "左图", "右图", "探测点位置", "性别", "情绪类型",
            "情绪面孔位置", "图片", "探测点一致性", "控制条件" };
        private static readonly string[] VisualSearch = { "左上图", "右上图", "左下图", "右下图", "性别",
            "图片", "情绪面孔位置", "正确面孔位置" };

        private static readonly HashSet<string> ReservedExportHeaders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "TimeUTC", "SubjectUID", "StudentId", "Phone", "Group", "Module", "Phase", "Series", "Trial",
            "LeftImage", "RightImage", "TopLeftImage", "TopRightImage", "BottomLeftImage", "BottomRightImage",
            "Target", "TargetCongruent", "RESP", "RT_ms", "TargetOnsetUTC", "ResponseUTC", "ACC", "Timeout",
            "ValidRT", "OriginalValidRT", "DesktopValidRT", "FilterReason", "AppliedMinRT_ms", "AppliedMaxRT_ms",
            "Fixation_ms", "Interval1_ms", "Interval3_ms", "Cue_ms", "Interval2_ms", "TargetLimit_ms",
            "Feedback_ms", "MinRT_ms", "MaxRT_ms", "RTOrigin", "EyeGazeData", "ControlCsvLine", "OrderMode", "RandomSeed"
        };

        private CsvTable(string[] headers, IReadOnlyList<CsvRow> rows, string experimentType)
        {
            Headers = headers;
            Rows = rows;
            ExperimentType = experimentType;
        }

        public string[] Headers { get; }
        public IReadOnlyList<CsvRow> Rows { get; }
        public string ExperimentType { get; }
        public string DisplayType => ExperimentType == "dotProbe" ? "点探测" :
            ExperimentType == "visualSearch" ? "视觉搜索" : "CSV";

        public static CsvTable Parse(byte[] bytes, bool requireExperiment)
        {
            int start = bytes.Length >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf ? 3 : 0;
            string text;
            try
            {
                text = new UTF8Encoding(false, true).GetString(bytes, start, bytes.Length - start);
            }
            catch (DecoderFallbackException)
            {
                throw new InvalidDataException("CSV 编码无效。请在 Excel 或 WPS 中另存为 UTF-8 CSV。");
            }
            if (text.IndexOf('\0') >= 0)
                throw new InvalidDataException("CSV 含有无效字符。请重新保存为 UTF-8 CSV。");

            var records = ReadRecords(text);
            if (records.Count == 0)
                throw new InvalidDataException("CSV 缺少表头。");
            string[] headers = records[0].Cells.Select(value => value.Trim()).ToArray();
            var rows = records.Skip(1).ToList();
            string type = null;
            if (headers.Length >= DotProbe.Length && headers.Take(DotProbe.Length).SequenceEqual(DotProbe))
            {
                type = "dotProbe";
                ValidateExtraHeaders(headers, DotProbe.Length);
            }
            else if (headers.Length >= VisualSearch.Length && headers.Take(VisualSearch.Length).SequenceEqual(VisualSearch))
            {
                type = "visualSearch";
                ValidateExtraHeaders(headers, VisualSearch.Length);
            }
            if (requireExperiment && (type == null || rows.Count == 0))
            {
                throw new InvalidDataException(type == null
                    ? "表头与 ABias 点探测或视觉搜索格式不匹配。普通表格可在「CSV 文件」中导入。"
                    : "表格只有表头。请至少填入一条试次。");
            }

            foreach (var row in rows)
            {
                if (row.Cells.Length != headers.Length)
                    throw new InvalidDataException($"第 {row.Line} 行有 {row.Cells.Length} 列，表头有 {headers.Length} 列。");
                if (!requireExperiment)
                    continue;
                if (type == "dotProbe")
                {
                    string position = row.Cells[2].Trim();
                    if (!IsLeftPosition(position) && !IsRightPosition(position))
                        throw new InvalidDataException(
                            $"第 {row.Line} 行，第 3 列探测点位置“{position}”无效，须填写 左、右、Left 或 Right（忽略大小写）。");
                }
                int imageColumns = type == "dotProbe" ? 2 : 4;
                for (int column = 0; column < imageColumns; ++column)
                {
                    string path = NormalizeReference(row.Cells[column]);
                    if (!IsRelativeImagePath(path))
                        throw new InvalidDataException($"第 {row.Line} 行，第 {column + 1} 列需要填写相对 PNG 或 JPEG 路径。");
                    row.Images.Add(new ImageReference(path, row.Line, column + 1));
                }
                if (type == "visualSearch" && !new[] { "1", "2", "3", "4" }.Contains(row.Cells[7].Trim()))
                    throw new InvalidDataException($"第 {row.Line} 行，第 8 列的正确面孔位置须填写 1、2、3 或 4。");
            }
            return new CsvTable(headers, rows, type);
        }

        private static void ValidateExtraHeaders(string[] headers, int baseCount)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int index = 0; index < headers.Length; ++index)
            {
                string header = headers[index];
                if (index >= baseCount && string.IsNullOrWhiteSpace(header))
                    throw new InvalidDataException($"第 {index + 1} 列扩展表头不能为空。");
                if (index >= baseCount && ReservedExportHeaders.Contains(header))
                    throw new InvalidDataException($"第 {index + 1} 列扩展表头“{header}”是导出保留字段，请更名。");
                if (!seen.Add(header))
                {
                    throw new InvalidDataException(index >= baseCount
                        ? $"第 {index + 1} 列扩展表头“{header}”与已有表头重名（忽略大小写）。"
                        : $"第 {index + 1} 列表头“{header}”重复。");
                }
            }
        }

        private static bool IsLeftPosition(string position)
        {
            return string.Equals(position, "左", StringComparison.Ordinal) ||
                string.Equals(position, "Left", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsRightPosition(string position)
        {
            return string.Equals(position, "右", StringComparison.Ordinal) ||
                string.Equals(position, "Right", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsRelativeImagePath(string path)
        {
            var invalid = Path.GetInvalidFileNameChars();
            return !Path.IsPathRooted(path) && IsImageExtension(Path.GetExtension(path)) &&
                path.Split('/').All(part => part.Length > 0 && !part.EndsWith(".", StringComparison.Ordinal) &&
                    !part.EndsWith(" ", StringComparison.Ordinal) && part.IndexOfAny(invalid) < 0);
        }

        public static bool IsImageExtension(string extension)
        {
            return string.Equals(extension, ".png", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(extension, ".jpg", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(extension, ".jpeg", StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeReference(string cell)
        {
            string path = cell.Trim().Replace('\\', '/');
            if (path.StartsWith("(", StringComparison.Ordinal))
            {
                int depth = 0;
                for (int index = 0; index < path.Length; index++)
                {
                    if (path[index] == '(')
                        depth++;
                    else if (path[index] == ')' && --depth == 0)
                    {
                        path = path.Substring(index + 1).Trim();
                        break;
                    }
                }
            }
            const string unityRoot = "TestImg/";
            return path.StartsWith(unityRoot, StringComparison.Ordinal) ? path.Substring(unityRoot.Length) : path;
        }

        private enum FieldState { Unquoted, Quoted, AfterQuote }

        private static List<CsvRow> ReadRecords(string text)
        {
            var output = new List<CsvRow>();
            var cells = new List<string>();
            var field = new StringBuilder();
            var state = FieldState.Unquoted;
            int line = 1;
            int recordLine = 1;

            void EndField()
            {
                cells.Add(field.ToString());
                field.Clear();
                state = FieldState.Unquoted;
            }
            void EndRecord()
            {
                EndField();
                if (cells.Count > 1 || !string.IsNullOrWhiteSpace(cells[0]))
                    output.Add(new CsvRow(recordLine, cells.ToArray()));
                cells.Clear();
                recordLine = line + 1;
            }

            for (int index = 0; index < text.Length; ++index)
            {
                char character = text[index];
                bool newline = character == '\r' || character == '\n';
                if (state == FieldState.Quoted)
                {
                    if (character == '"') state = FieldState.AfterQuote;
                    else field.Append(newline ? '\n' : character);
                }
                else if (newline) EndRecord();
                else if (character == ',') EndField();
                else if (character == '"' && state == FieldState.AfterQuote)
                {
                    field.Append('"');
                    state = FieldState.Quoted;
                }
                else if (character == '"' && field.Length == 0) state = FieldState.Quoted;
                else if (character == '"' || state == FieldState.AfterQuote)
                    throw new InvalidDataException($"第 {line} 行，第 {cells.Count + 1} 列的 CSV 引号格式有误。");
                else field.Append(character);

                if (newline)
                {
                    if (character == '\r' && index + 1 < text.Length && text[index + 1] == '\n')
                        index++;
                    line++;
                }
            }
            if (state == FieldState.Quoted)
                throw new InvalidDataException($"第 {line} 行，第 {cells.Count + 1} 列缺少结束引号。");
            EndRecord();
            return output;
        }
    }
}
