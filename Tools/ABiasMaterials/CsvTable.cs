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

        private static readonly Dictionary<string, string> Aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["left_pic"] = DotProbe[0], ["leftpic"] = DotProbe[0], ["left_image"] = DotProbe[0], ["leftimage"] = DotProbe[0],
            ["right_pic"] = DotProbe[1], ["rightpic"] = DotProbe[1], ["right_image"] = DotProbe[1], ["rightimage"] = DotProbe[1],
            ["target"] = DotProbe[2], ["probe_pos"] = DotProbe[2], ["probepos"] = DotProbe[2],
            ["gender"] = DotProbe[3], ["sex"] = DotProbe[3],
            ["情绪面孔类型"] = DotProbe[4], ["emotion"] = DotProbe[4], ["emotion_type"] = DotProbe[4],
            ["face_pos"] = DotProbe[5], ["emotion_pos"] = DotProbe[5],
            ["pic"] = DotProbe[6], ["image_id"] = DotProbe[6], ["img_id"] = DotProbe[6],
            ["congruency"] = DotProbe[7], ["target_congruent"] = DotProbe[7],
            ["condition"] = DotProbe[8], ["control_condition"] = DotProbe[8]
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
            ExperimentType == "visualSearch" ? "视觉搜索" : "表格";

        internal static bool HasExperimentHeader(string[] headers)
        {
            try
            {
                return Identify(headers, out _) != null;
            }
            catch (InvalidDataException)
            {
                return false;
            }
        }

        private static string NormalizeHeader(string header)
        {
            string name = (header ?? "").Trim().ToLowerInvariant();
            if (name.StartsWith("prac_", StringComparison.Ordinal))
                name = name.Substring("prac_".Length);
            else if (name.StartsWith("pra_", StringComparison.Ordinal))
                name = name.Substring("pra_".Length);
            int suffix = name.LastIndexOf('_');
            if (suffix > 0 && suffix < name.Length - 1)
            {
                bool digits = true;
                for (int i = suffix + 1; i < name.Length; i++)
                {
                    if (name[i] < '0' || name[i] > '9')
                    {
                        digits = false;
                        break;
                    }
                }
                while (digits)
                {
                    name = name.Substring(0, suffix);
                    suffix = name.LastIndexOf('_');
                    if (suffix <= 0 || suffix >= name.Length - 1)
                    {
                        digits = false;
                        break;
                    }
                    for (int i = suffix + 1; i < name.Length; i++)
                    {
                        if (name[i] < '0' || name[i] > '9')
                        {
                            digits = false;
                            break;
                        }
                    }
                }
            }
            return name;
        }

        private static bool TryResolveStandard(string name, out string standard)
        {
            if (Aliases.TryGetValue(name, out standard))
                return true;
            foreach (string field in DotProbe)
            {
                if (string.Equals(field, name, StringComparison.OrdinalIgnoreCase))
                {
                    standard = field;
                    return true;
                }
            }
            foreach (string field in VisualSearch)
            {
                if (string.Equals(field, name, StringComparison.OrdinalIgnoreCase))
                {
                    standard = field;
                    return true;
                }
            }
            standard = null;
            return false;
        }

        private static string Identify(string[] headers, out int[] columns)
        {
            var lookup = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < headers.Length; i++)
            {
                string name = NormalizeHeader(headers[i]);
                if (!TryResolveStandard(name, out string standard))
                    continue;
                if (lookup.TryGetValue(standard, out int existing))
                    throw new InvalidDataException(
                        $"表头第 {existing + 1} 列与第 {i + 1} 列都映射到标准字段「{standard}」，请删除或重命名重复列。");
                lookup.Add(standard, i);
            }
            foreach (var schema in new[] { DotProbe, VisualSearch })
            {
                bool complete = true;
                for (int i = 0; i < schema.Length; i++)
                {
                    if (lookup.ContainsKey(schema[i])) continue;
                    // Practice workbooks omit the gender column; only dot-probe may fill it with "".
                    if (schema == DotProbe && i == 3) continue;
                    complete = false;
                    break;
                }
                if (!complete) continue;
                columns = new int[schema.Length];
                for (int i = 0; i < schema.Length; i++)
                    columns[i] = lookup.TryGetValue(schema[i], out int column) ? column : -1;
                return schema == DotProbe ? "dotProbe" : "visualSearch";
            }
            columns = null;
            return null;
        }

        public static CsvTable ParseFile(string path, byte[] bytes, bool requireExperiment)
        {
            if (string.Equals(Path.GetExtension(path), ".xlsx", StringComparison.OrdinalIgnoreCase) ||
                (bytes.Length >= 4 && bytes[0] == 'P' && bytes[1] == 'K' && bytes[2] == 3 && bytes[3] == 4))
            {
                var records = XlsxTableReader.Read(bytes, requireExperiment, out var formulaErrors);
                return FromRecords(records, requireExperiment, formulaErrors);
            }
            return Parse(bytes, requireExperiment);
        }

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

            return FromRecords(ReadRecords(text), requireExperiment);
        }

        private static CsvTable FromRecords(List<CsvRow> records, bool requireExperiment,
            IReadOnlyDictionary<(int Line, int Column), string> formulaErrors = null)
        {
            if (records.Count == 0)
                throw new InvalidDataException("表格缺少表头。");
            string[] headers = records[0].Cells;
            var rows = records.Skip(1).ToList();
            foreach (var row in rows)
                if (row.Cells.Length != headers.Length)
                    throw new InvalidDataException($"第 {row.Line} 行有 {row.Cells.Length} 列，表头有 {headers.Length} 列。");
            if (!requireExperiment)
                return new CsvTable(headers, rows, null);

            string type = Identify(headers, out int[] columns);
            if (type == null)
                throw new InvalidDataException("表头与点探测或视觉搜索格式不匹配。普通表格可在「表格文件（XLSX / CSV）」中导入。");
            if (rows.Count == 0)
                throw new InvalidDataException("表格只有表头。请至少填入一条试次。");

            bool dot = type == "dotProbe";
            for (int i = 0; i < rows.Count; i++)
            {
                var source = rows[i];
                for (int j = 0; j < columns.Length; j++)
                {
                    int sourceColumn = columns[j];
                    if (sourceColumn < 0 || formulaErrors == null) continue;
                    if (formulaErrors.TryGetValue((source.Line, sourceColumn), out string location))
                        throw new InvalidDataException(
                            $"{location} 的公式无缓存结果且无法自动求值。请在 Excel/WPS 中重新保存一次以写入公式结果。");
                }
                var row = new CsvRow(source.Line,
                    columns.Select(column => column < 0 ? "" : source.Cells[column]).ToArray());
                rows[i] = row;
                int target = dot ? 2 : 7;
                string position = row.Cells[target].Trim();
                if (dot && !IsLeftPosition(position) && !IsRightPosition(position))
                    throw new InvalidDataException($"第 {row.Line} 行，第 3 列探测点位置“{position}”无效，须填写 左、右、Left 或 Right（忽略大小写）。");
                if (!dot && !new[] { "1", "2", "3", "4" }.Contains(position))
                    throw new InvalidDataException($"第 {row.Line} 行，第 8 列的正确面孔位置须填写 1、2、3 或 4。");
                row.Cells[target] = position;
                for (int column = 0; column < (dot ? 2 : 4); column++)
                {
                    string path = NormalizeReference(row.Cells[column]);
                    if (!IsRelativeImagePath(path))
                        throw new InvalidDataException($"第 {row.Line} 行，第 {column + 1} 列需要填写相对 PNG 或 JPEG 路径。");
                    row.Cells[column] = path;
                    row.Images.Add(new ImageReference(path, row.Line, column + 1));
                }
            }
            return new CsvTable((string[])(dot ? DotProbe : VisualSearch).Clone(), rows, type);
        }

        public byte[] ToUtf8CsvBytes(IReadOnlyDictionary<string, string> imagePathOverrides = null)
        {
            var output = new StringBuilder();
            char[] special = { ',', '"', '\r', '\n' };
            void WriteRecord(string[] cells, int imageCount)
            {
                for (int i = 0; i < cells.Length; i++)
                {
                    if (i > 0) output.Append(',');
                    string value = cells[i];
                    if (i < imageCount && imagePathOverrides != null && imagePathOverrides.TryGetValue(value, out string path))
                        value = path;
                    if (value.IndexOfAny(special) >= 0)
                        output.Append('"').Append(value.Replace("\"", "\"\"")).Append('"');
                    else
                        output.Append(value);
                }
                output.Append("\r\n");
            }
            WriteRecord(Headers, 0);
            foreach (var row in Rows)
                WriteRecord(row.Cells, row.Images.Count);
            return new UTF8Encoding(false).GetBytes(output.ToString());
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
            return !string.IsNullOrWhiteSpace(path) && !Path.IsPathRooted(path) && IsImageExtension(Path.GetExtension(path)) &&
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
            return path.StartsWith(unityRoot, StringComparison.OrdinalIgnoreCase) ? path.Substring(unityRoot.Length) : path;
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
