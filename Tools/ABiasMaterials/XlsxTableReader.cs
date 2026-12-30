using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace ABiasMaterials
{
    internal static class XlsxTableReader
    {
        internal const int MaxSize = 16 * 1024 * 1024;
        private const int MaxCells = 2 * 1024 * 1024;
        private const int MaxRow = 1048576;
        private const int MaxColumn = 16384;

        public static List<CsvRow> Read(byte[] bytes, bool requireExperiment)
        {
            return Read(bytes, requireExperiment, out _);
        }

        public static List<CsvRow> Read(byte[] bytes, bool requireExperiment,
            out Dictionary<(int Line, int Column), string> formulaErrors)
        {
            formulaErrors = new Dictionary<(int Line, int Column), string>();
            if (bytes.Length > MaxSize)
                throw new InvalidDataException("XLSX 文件不能超过 16 MiB。");
            try
            {
                using (var archive = new ZipArchive(new MemoryStream(bytes, false), ZipArchiveMode.Read))
                {
                    long remaining = MaxSize;
                    foreach (var entry in archive.Entries)
                    {
                        if (entry.Length < 0 || entry.Length > remaining)
                            throw new InvalidDataException("XLSX 解压后总大小不能超过 16 MiB。");
                        remaining -= entry.Length;
                    }
                    var sheets = ReadSheets(archive);
                    var strings = new List<string>();
                    if (archive.GetEntry("xl/sharedStrings.xml") != null)
                        foreach (var item in Elements(archive, "xl/sharedStrings.xml", "si"))
                            strings.Add(RichText(item));

                    SheetData first = null;
                    var visited = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var sheet in sheets)
                    {
                        if (!visited.Add(sheet.Path))
                            throw new InvalidDataException($"工作表“{sheet.Name}”重复引用了 {sheet.Path}。");
                        var data = ReadRowsRaw(archive, sheet.Path, strings);
                        CsvRow header = data.Rows.FirstOrDefault(row =>
                            row.Cells.Any(cell => !string.IsNullOrWhiteSpace(cell)));
                        if (header == null) continue;
                        if (!requireExperiment || CsvTable.HasExperimentHeader(header.Cells))
                            return FinalizeSheet(data, formulaErrors);
                        if (first == null) first = data;
                    }
                    if (first != null)
                        return FinalizeSheet(first, formulaErrors);
                    throw new InvalidDataException("XLSX 中没有非空工作表。");
                }
            }
            catch (XmlException error)
            {
                throw new InvalidDataException("XLSX 内的 XML 格式无效：" + error.Message, error);
            }
        }

        private static List<(string Name, string Path)> ReadSheets(ZipArchive archive)
        {
            var targets = new Dictionary<string, string>();
            foreach (var rel in Elements(archive, "xl/_rels/workbook.xml.rels", "Relationship"))
            {
                string id = (string)rel.Attribute("Id");
                string target = (string)rel.Attribute("Target");
                if (id == null || string.IsNullOrEmpty(target) || (string)rel.Attribute("TargetMode") == "External")
                    continue;
                var part = new Uri(new Uri("http://workbook/xl/workbook.xml"), target.Replace('\\', '/'));
                if (part.Host == "workbook")
                    targets[id] = Uri.UnescapeDataString(part.AbsolutePath.TrimStart('/'));
            }
            var sheets = new List<(string, string)>();
            foreach (var sheet in Elements(archive, "xl/workbook.xml", "sheet"))
            {
                string id = sheet.Attributes().FirstOrDefault(a => a.Name.LocalName == "id")?.Value;
                string name = (string)sheet.Attribute("name");
                if (id == null || !targets.TryGetValue(id, out string path))
                    throw new InvalidDataException($"工作表“{name}”缺少有效的文件关联。");
                sheets.Add((name, path));
            }
            return sheets;
        }

        // Bound actual decompression even if the ZIP directory lies about its size.
        private static IEnumerable<XElement> Elements(ZipArchive archive, string path, string name)
        {
            var part = archive.GetEntry(path) ?? throw new InvalidDataException($"XLSX 缺少 {path}。");
            var bytes = new byte[(int)part.Length];
            using (var stream = part.Open())
            {
                int offset = 0;
                while (offset < bytes.Length)
                {
                    int count = stream.Read(bytes, offset, bytes.Length - offset);
                    if (count == 0) throw new InvalidDataException($"XLSX 文件不完整：{path}。");
                    offset += count;
                }
                if (stream.ReadByte() != -1)
                    throw new InvalidDataException($"XLSX 部件大小异常：{path}。");
            }
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using (var reader = XmlReader.Create(new MemoryStream(bytes, false), settings))
            {
                reader.MoveToContent();
                while (!reader.EOF)
                {
                    if (reader.NodeType == XmlNodeType.Element && reader.LocalName == name &&
                        (name != "row" || reader.Depth == 2))
                        yield return (XElement)XNode.ReadFrom(reader);
                    else
                        reader.Read();
                }
            }
        }

        private static string RichText(XElement item)
        {
            if (item == null) return "";
            var ns = item.Name.Namespace;
            return string.Concat(item.Elements().SelectMany(child =>
                child.Name == ns + "r" ? child.Elements(ns + "t") :
                child.Name == ns + "t" ? new[] { child } : Enumerable.Empty<XElement>()).Select(t => t.Value));
        }

        private static int PositiveIndex(string value, int max)
        {
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int number) ||
                number < 1 || number > max)
                throw new InvalidDataException($"XLSX 行号或列号无效：{value}。");
            return number;
        }

        private static int ColumnIndex(string reference)
        {
            int column = 0;
            foreach (char ch in reference.ToUpperInvariant())
            {
                if (ch < 'A' || ch > 'Z') break;
                column = column * 26 + ch - 'A' + 1;
                if (column > MaxColumn) throw new InvalidDataException($"XLSX 列号越界：{reference}。");
            }
            if (column == 0) throw new InvalidDataException($"XLSX 单元格引用无效：{reference}。");
            return column - 1;
        }

        private sealed class SheetData
        {
            public readonly List<CsvRow> Rows = new List<CsvRow>();
            public readonly Dictionary<int, CsvRow> ByLine = new Dictionary<int, CsvRow>();
            public readonly Dictionary<(int Line, int Column), string> Formulas =
                new Dictionary<(int Line, int Column), string>();
        }

        private static SheetData ReadRowsRaw(ZipArchive archive, string path, List<string> strings)
        {
            var data = new SheetData();
            var rows = data.Rows;
            var byLine = data.ByLine;
            var formulas = data.Formulas;
            int line = 0, cellCount = 0;
            int textBudget = MaxSize;
            foreach (var row in Elements(archive, path, "row"))
            {
                var ns = row.Name.Namespace;
                string number = (string)row.Attribute("r");
                if (number == null)
                {
                    string first = (string)row.Element(ns + "c")?.Attribute("r");
                    if (first != null)
                        number = first.TrimStart("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz".ToCharArray());
                }
                line = number == null ? line + 1 : PositiveIndex(number, MaxRow);
                if (line > MaxRow || byLine.ContainsKey(line))
                    throw new InvalidDataException($"XLSX 行号越界或重复：{line}。");
                int column = -1;
                var cells = new List<string>();
                foreach (var cell in row.Elements(ns + "c"))
                {
                    string reference = (string)cell.Attribute("r");
                    column = reference == null ? column + 1 : ColumnIndex(reference);
                    if (column >= MaxColumn || cellCount + column >= MaxCells)
                        throw new InvalidDataException("XLSX 工作表过大或空列过多。");
                    while (cells.Count <= column) cells.Add("");
                    string value = (string)cell.Element(ns + "v") ?? "";
                    var formula = cell.Element(ns + "f");
                    if (formula != null && value.Length == 0)
                        formulas[(line, column)] = formula.Value;
                    else
                    {
                        switch ((string)cell.Attribute("t"))
                        {
                            case "s":
                                if (!int.TryParse(value, out int index) || index < 0 || index >= strings.Count)
                                    throw new InvalidDataException($"第 {line} 行，第 {column + 1} 列共享字符串索引无效。");
                                value = strings[index];
                                break;
                            case "inlineStr": value = RichText(cell.Element(ns + "is")); break;
                            case "b": value = value == "1" || value == "true" ? "TRUE" : "FALSE"; break;
                        }
                        // A small shared string table can otherwise expand into gigabytes of CSV.
                        textBudget -= value.Length;
                        if (textBudget < 0)
                            throw new InvalidDataException("XLSX 工作表文本总量过大。");
                        cells[column] = value;
                    }
                }
                if (cells.Count == 0) continue;
                var record = new CsvRow(line, cells.ToArray());
                rows.Add(record);
                byLine.Add(line, record);
                cellCount += cells.Count;
            }
            return data;
        }

        private static List<CsvRow> FinalizeSheet(SheetData data,
            Dictionary<(int Line, int Column), string> formulaErrors)
        {
            var rows = data.Rows;
            EvaluateFormulas(data.Formulas, data.ByLine, formulaErrors);
            rows.RemoveAll(row => row.Cells.All(string.IsNullOrWhiteSpace));
            if (rows.Count == 0) return rows;
            int width = rows.Max(row => row.Cells.Length);
            if ((long)width * rows.Count > MaxCells)
                throw new InvalidDataException("XLSX 工作表过大或空列过多。");
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                if (row.Cells.Length == width) continue;
                var padded = new string[width];
                row.Cells.CopyTo(padded, 0);
                for (int j = row.Cells.Length; j < width; j++) padded[j] = "";
                rows[i] = new CsvRow(row.Line, padded);
            }
            return rows;
        }

        // Only local A1 references, quoted literals and concatenation. Never run external functions.
        private static readonly Regex Operand = new Regex(
            @"\G\s*(?:""(?<literal>(?:[^""]|"""")*)""|\$?(?<col>[a-zA-Z]{1,3})\$?(?<row>[0-9]+))\s*(?<more>&|$)");

        private static string ColumnName(int column)
        {
            var name = new StringBuilder();
            int value = column + 1;
            while (value > 0)
            {
                value--;
                name.Insert(0, (char)('A' + value % 26));
                value /= 26;
            }
            return name.ToString();
        }

        private static void EvaluateFormulas(Dictionary<(int Line, int Column), string> pending,
            Dictionary<int, CsvRow> rows, Dictionary<(int Line, int Column), string> errors)
        {
            int budget = MaxSize;
            var failed = new HashSet<(int Line, int Column)>();
            string Value(int line, int column, int depth)
            {
                if (!rows.TryGetValue(line, out var row) || column >= row.Cells.Length) return "";
                var key = (line, column);
                if (failed.Contains(key)) return "";
                if (!pending.TryGetValue(key, out string formula)) return row.Cells[column];
                if (depth > 128 || row.Cells[column] == null)
                    throw new InvalidDataException($"第 {line} 行，第 {column + 1} 列公式循环引用或嵌套过深。");
                row.Cells[column] = null;
                string expression = (formula ?? "").Trim().TrimStart('=');
                var result = new StringBuilder();
                int offset = 0;
                bool ok = expression.Length > 0;
                bool dependencyFailed = false;
                while (ok)
                {
                    var match = Operand.Match(expression, offset);
                    if (!match.Success)
                    {
                        ok = false;
                        break;
                    }
                    string part;
                    if (match.Groups["literal"].Success)
                        part = match.Groups["literal"].Value.Replace("\"\"", "\"");
                    else
                    {
                        int referenceLine = PositiveIndex(match.Groups["row"].Value, MaxRow);
                        int referenceColumn = ColumnIndex(match.Groups["col"].Value);
                        if (failed.Contains((referenceLine, referenceColumn)))
                            dependencyFailed = true;
                        part = Value(referenceLine, referenceColumn, depth + 1);
                    }
                    budget -= part.Length;
                    if (budget < 0 || result.Length + part.Length > 32767)
                        throw new InvalidDataException("XLSX 公式计算结果过长。");
                    result.Append(part);
                    if (match.Groups["more"].Value.Length == 0) break;
                    offset += match.Length;
                }
                pending.Remove(key);
                if (!ok || dependencyFailed)
                {
                    result.Clear();
                    failed.Add(key);
                    errors[key] = $"第 {line} 行 {ColumnName(column)}{line}";
                }
                return row.Cells[column] = result.ToString();
            }

            foreach (var cell in pending.Keys.ToArray())
                Value(cell.Line, cell.Column, 0);
        }
    }
}
