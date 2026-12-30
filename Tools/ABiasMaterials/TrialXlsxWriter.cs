using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security;
using System.Text;

namespace ABiasMaterials
{
    internal static class TrialXlsxWriter
    {
        private const string SheetNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        private const string RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

        private static readonly string[] PreferredOrder =
        {
            "SourceFile", "SubjectUID", "StudentId", "Phone", "Group",
            "Module", "Phase", "Series", "TimeUTC", "Trial",
            "LeftImage", "RightImage", "TopLeftImage", "TopRightImage", "BottomLeftImage", "BottomRightImage",
            "Target", "TargetCongruent", "RESP", "RT_ms", "TargetOnsetUTC", "ResponseUTC",
            "ACC", "Timeout", "ValidRT", "OriginalValidRT", "DesktopValidRT", "FilterReason", "AppliedMinRT_ms", "AppliedMaxRT_ms",
            "Fixation_ms", "Interval1_ms", "Interval3_ms", "Cue_ms", "Interval2_ms",
            "TargetLimit_ms", "Feedback_ms", "MinRT_ms", "MaxRT_ms", "RTOrigin", "EyeGazeData"
        };

        public static string ExportSingleSession(TrialSessionItem session, TrialFilterSettings filter, string outputDirectory)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            Directory.CreateDirectory(outputDirectory);

            string baseName = BuildSafeExportBaseName(session);
            string xlsxPath = Path.Combine(outputDirectory, baseName + ".xlsx");
            var columns = BuildColumns(new[] { session }, includeSourceFile: false);

            var validRows = BuildDataMatrix(new[] { session }, columns, onlyValid: true);
            var allRows = BuildDataMatrix(new[] { session }, columns, onlyValid: false);
            var summaryRows = BuildSummaryMatrix(new[] { session }, filter);
            var guideRows = BuildFieldGuideMatrix(columns, filter);

            WriteWorkbook(xlsxPath,
                ("有效实验数据", columns, validRows, true),
                ("全部原始数据", columns, allRows, true),
                ("场次汇总统计", null, summaryRows, false),
                ("数据来源说明", null, guideRows, false));

            string localizedDir = Path.Combine(outputDirectory, "中文表头CSV");
            Directory.CreateDirectory(localizedDir);
            WriteUtf8BomCsv(Path.Combine(localizedDir, baseName + "_有效数据.csv"), columns, validRows);
            WriteUtf8BomCsv(Path.Combine(localizedDir, baseName + "_全部原始.csv"), columns, allRows);

            return xlsxPath;
        }

        public static string ExportMergedSessions(IReadOnlyList<TrialSessionItem> sessions, TrialFilterSettings filter, string outputXlsxPath)
        {
            if (sessions == null || sessions.Count == 0)
                throw new InvalidOperationException("请至少勾选一场实验记录后再合并导出。");

            string dir = Path.GetDirectoryName(outputXlsxPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var columns = BuildColumns(sessions, includeSourceFile: true);
            var validRows = BuildDataMatrix(sessions, columns, onlyValid: true);
            var allRows = BuildDataMatrix(sessions, columns, onlyValid: false);
            var summaryRows = BuildSummaryMatrix(sessions, filter);
            var guideRows = BuildFieldGuideMatrix(columns, filter);

            WriteWorkbook(outputXlsxPath,
                ("合并有效实验数据", columns, validRows, true),
                ("合并全部原始数据", columns, allRows, true),
                ("各场次汇总统计", null, summaryRows, false),
                ("数据来源说明", null, guideRows, false));

            return outputXlsxPath;
        }

        public static string ColumnName(int oneBasedIndex)
        {
            if (oneBasedIndex <= 0) throw new ArgumentOutOfRangeException(nameof(oneBasedIndex));
            var chars = new Stack<char>();
            int n = oneBasedIndex;
            while (n > 0)
            {
                int rem = (n - 1) % 26;
                chars.Push((char)('A' + rem));
                n = (n - 1) / 26;
            }
            return new string(chars.ToArray());
        }

        private static string BuildSafeExportBaseName(TrialSessionItem session)
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(session.StudentId)) parts.Add(session.StudentId.Trim());
            else if (!string.IsNullOrWhiteSpace(session.SubjectUID)) parts.Add(session.SubjectUID.Trim());
            if (!string.IsNullOrWhiteSpace(session.Group)) parts.Add(session.Group.Trim());
            if (!string.IsNullOrWhiteSpace(session.Module)) parts.Add(session.Module.Trim());
            if (!string.IsNullOrWhiteSpace(session.Phase)) parts.Add(session.Phase.Trim());
            parts.Add(Path.GetFileNameWithoutExtension(session.FileName));

            string raw = string.Join("_", parts);
            var invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(raw.Length);
            foreach (char ch in raw)
                sb.Append(invalid.Contains(ch) ? '_' : ch);
            return sb.ToString();
        }

        // Desktop overrides have their own keys. Keep the corresponding headset cells too,
        // including control-list columns which happen to use a computed column name.
        private static readonly HashSet<string> DesktopColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "SourceFile", "SubjectUID", "StudentId", "Phone", "Group", "Module", "Phase",
            "OriginalValidRT", "DesktopValidRT", "FilterReason", "AppliedMinRT_ms", "AppliedMaxRT_ms"
        };

        internal static string RawColumnKey(string header)
        {
            return DesktopColumns.Contains(header) || header.StartsWith("Raw.", StringComparison.OrdinalIgnoreCase)
                ? "Raw." + header : header;
        }

        private static List<string> BuildColumns(IEnumerable<TrialSessionItem> sessions, bool includeSourceFile)
        {
            var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var extras = new List<string>();

            if (includeSourceFile) present.Add("SourceFile");
            present.Add("SubjectUID");
            present.Add("StudentId");
            present.Add("Phone");
            present.Add("Group");
            present.Add("Module");
            present.Add("Phase");
            present.UnionWith(new[] { "OriginalValidRT", "DesktopValidRT", "FilterReason", "AppliedMinRT_ms", "AppliedMaxRT_ms" });

            var knownSet = new HashSet<string>(PreferredOrder, StringComparer.OrdinalIgnoreCase);
            foreach (var session in sessions)
            {
                foreach (string h in session.Parsed.RawHeaders)
                {
                    if (string.IsNullOrWhiteSpace(h)) continue;
                    string key = RawColumnKey(h);
                    if (knownSet.Contains(key))
                        present.Add(key);
                    else if (present.Add(key))
                        extras.Add(key);
                }
            }

            var ordered = new List<string>();
            foreach (string col in PreferredOrder)
            {
                if (present.Contains(col))
                    ordered.Add(col);
            }
            ordered.AddRange(extras);
            return ordered;
        }

        private static List<string[]> BuildDataMatrix(IEnumerable<TrialSessionItem> sessions, List<string> columns, bool onlyValid)
        {
            var rows = new List<string[]>();
            foreach (var session in sessions)
            {
                foreach (var row in session.Parsed.Rows)
                {
                    if (onlyValid && !row.IsValid) continue;
                    var line = new string[columns.Count];
                    for (int i = 0; i < columns.Count; i++)
                    {
                        line[i] = ResolveCellValue(session, row, columns[i]);
                    }
                    rows.Add(line);
                }
            }
            return rows;
        }

        internal static string ResolveCellValue(TrialSessionItem session, TrialRecordRow row, string col)
        {
            if (col.StartsWith("Raw.", StringComparison.OrdinalIgnoreCase)) return row.Get(col.Substring(4));
            if (col.Equals("SourceFile", StringComparison.OrdinalIgnoreCase)) return session.FileName;
            if (col.Equals("SubjectUID", StringComparison.OrdinalIgnoreCase)) return PreferOverride(session.SubjectUID, row.Get("SubjectUID"));
            if (col.Equals("StudentId", StringComparison.OrdinalIgnoreCase)) return PreferOverride(session.StudentId, row.Get("StudentId"));
            if (col.Equals("Phone", StringComparison.OrdinalIgnoreCase)) return PreferOverride(session.Phone, row.Get("Phone"));
            if (col.Equals("Group", StringComparison.OrdinalIgnoreCase)) return PreferOverride(session.Group, row.Get("Group"));
            if (col.Equals("Module", StringComparison.OrdinalIgnoreCase)) return PreferOverride(session.Module, row.Get("Module"));
            if (col.Equals("Phase", StringComparison.OrdinalIgnoreCase)) return PreferOverride(session.Phase, row.Get("Phase"));
            if (col.Equals("OriginalValidRT", StringComparison.OrdinalIgnoreCase)) return row.Values.ContainsKey("ValidRT") ? row.Get("ValidRT") : row.Get("OriginalValidRT");
            if (col.Equals("DesktopValidRT", StringComparison.OrdinalIgnoreCase)) return row.IsValid ? "1" : "0";
            if (col.Equals("AppliedMinRT_ms", StringComparison.OrdinalIgnoreCase)) return row.MinRtUsed.ToString("R", CultureInfo.InvariantCulture);
            if (col.Equals("AppliedMaxRT_ms", StringComparison.OrdinalIgnoreCase)) return row.MaxRtUsed.ToString("R", CultureInfo.InvariantCulture);
            if (col.Equals("FilterReason", StringComparison.OrdinalIgnoreCase)) return row.FilterReason;
            return row.Get(col);
        }

        private static string PreferOverride(string desktopValue, string rawValue)
        {
            return !string.IsNullOrWhiteSpace(desktopValue) ? desktopValue.Trim() : (rawValue ?? "").Trim();
        }

        private static List<string[]> BuildSummaryMatrix(IEnumerable<TrialSessionItem> sessions, TrialFilterSettings filter)
        {
            var rows = new List<string[]>
            {
                new[]
                {
                    "原始文件名", "来源通道", "被试编号(UID)", "学号", "电话号码", "组别",
                    "实验模块", "实验阶段", "范式", "总试次数", "有效试次数", "异常剔除数",
                    "剔除率(%)", "超时数", "有效正确率ACC(%)", "有效平均RT(ms)", "当前RT筛选规则"
                }
            };

            string rule = (filter ?? new TrialFilterSettings()).DescribeRule();
            foreach (var s in sessions)
            {
                double excludeRate = s.TotalTrials == 0 ? 0.0 : s.ExcludedTrials * 100.0 / s.TotalTrials;
                rows.Add(new[]
                {
                    s.FileName, s.SourceChannel, s.SubjectUID, s.StudentId, s.Phone, s.Group,
                    s.Module, s.Phase, s.ExperimentMode,
                    s.TotalTrials.ToString(CultureInfo.InvariantCulture),
                    s.ValidTrials.ToString(CultureInfo.InvariantCulture),
                    s.ExcludedTrials.ToString(CultureInfo.InvariantCulture),
                    excludeRate.ToString("0.00", CultureInfo.InvariantCulture),
                    s.TimeoutTrials.ToString(CultureInfo.InvariantCulture),
                    s.ValidTrials == 0 ? "" : s.ValidAccPercent.ToString("0.00", CultureInfo.InvariantCulture),
                    s.MeanValidRtMs.HasValue ? s.MeanValidRtMs.Value.ToString("0.000", CultureInfo.InvariantCulture) : "",
                    rule
                });
            }
            return rows;
        }

        private static List<string[]> BuildFieldGuideMatrix(List<string> columns, TrialFilterSettings filter)
        {
            var rows = new List<string[]>
            {
                new[] { "中文表头", "原始字段", "数据来源", "记录方式与判定规则" }
            };
            string ruleText = (filter ?? new TrialFilterSettings()).DescribeRule();
            foreach (string col in columns)
            {
                var desc = TrialFieldCatalog.Describe(col);
                string note = col.Equals("DesktopValidRT", StringComparison.OrdinalIgnoreCase) || col.Equals("FilterReason", StringComparison.OrdinalIgnoreCase)
                    ? $"{desc.Note} 本次导出生效规则：{ruleText}。"
                    : desc.Note;
                rows.Add(new[] { desc.ChineseLabel, desc.RawKey, desc.Source, note });
            }
            return rows;
        }

        private static void WriteWorkbook(string xlsxPath, params (string Name, List<string> Columns, List<string[]> Rows, bool IsTrialTable)[] sheets)
        {
            string tempPath = xlsxPath + ".tmp";
            using (var fs = File.Create(tempPath))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                WriteZipEntry(zip, "[Content_Types].xml", BuildContentTypes(sheets.Length));
                WriteZipEntry(zip, "_rels/.rels", BuildRelationships("officeDocument", "xl/workbook.xml"));
                WriteZipEntry(zip, "xl/workbook.xml", BuildWorkbookXml(sheets.Select(s => s.Name).ToArray()));
                WriteZipEntry(zip, "xl/_rels/workbook.xml.rels", BuildWorkbookRels(sheets.Length));
                WriteZipEntry(zip, "xl/styles.xml", BuildStylesXml());

                for (int i = 0; i < sheets.Length; i++)
                {
                    var sheet = sheets[i];
                    string xml = sheet.IsTrialTable
                        ? BuildTrialWorksheetXml(sheet.Columns, sheet.Rows)
                        : BuildPlainWorksheetXml(sheet.Rows, isGuide: i == sheets.Length - 1);
                    WriteZipEntry(zip, $"xl/worksheets/sheet{i + 1}.xml", xml);
                }
            }

            if (File.Exists(xlsxPath))
                File.Replace(tempPath, xlsxPath, null);
            else
                File.Move(tempPath, xlsxPath);
        }

        private static string BuildTrialWorksheetXml(List<string> columns, List<string[]> dataRows)
        {
            var sb = new StringBuilder(Math.Max(4096, dataRows.Count * 256));
            sb.Append($"<worksheet xmlns=\"{SheetNs}\"><sheetViews><sheetView workbookViewId=\"0\">");
            sb.Append("<pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/>");
            sb.Append("</sheetView></sheetViews><cols>");

            var labels = columns.Select(c => TrialFieldCatalog.Describe(c).ChineseLabel).ToList();
            for (int i = 0; i < columns.Count; i++)
            {
                string key = columns[i];
                int width = key.EndsWith("UTC", StringComparison.OrdinalIgnoreCase) ? 28
                    : key.EndsWith("Image", StringComparison.OrdinalIgnoreCase) || key == "SourceFile" ? 34
                    : Math.Max(14, labels[i].Length * 2 + 5);
                sb.Append($"<col min=\"{i + 1}\" max=\"{i + 1}\" width=\"{width}\" customWidth=\"1\"/>");
            }
            sb.Append("</cols><sheetData>");

            // Header row
            sb.Append("<row r=\"1\" ht=\"24\" customHeight=\"1\">");
            for (int c = 0; c < labels.Count; c++)
            {
                string cellRef = ColumnName(c + 1) + "1";
                sb.Append($"<c r=\"{cellRef}\" s=\"2\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{XmlEscape(labels[c])}</t></is></c>");
            }
            sb.Append("</row>");

            // Data rows
            for (int r = 0; r < dataRows.Count; r++)
            {
                int rowNum = r + 2;
                var row = dataRows[r];
                sb.Append($"<row r=\"{rowNum}\">");
                for (int c = 0; c < columns.Count; c++)
                {
                    string val = c < row.Length ? (row[c] ?? "") : "";
                    if (val.Length == 0) continue;
                    string cellRef = ColumnName(c + 1) + rowNum;
                    if (TrialFieldCatalog.IsNumericColumn(columns[c]) &&
                        !columns[c].Equals("ValidRT", StringComparison.OrdinalIgnoreCase) &&
                        double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out double num) &&
                        !double.IsNaN(num) && !double.IsInfinity(num))
                    {
                        sb.Append($"<c r=\"{cellRef}\"><v>{num.ToString("G15", CultureInfo.InvariantCulture)}</v></c>");
                    }
                    else
                    {
                        sb.Append($"<c r=\"{cellRef}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{XmlEscape(val)}</t></is></c>");
                    }
                }
                sb.Append("</row>");
            }

            string lastCol = ColumnName(Math.Max(1, columns.Count));
            sb.Append($"</sheetData><autoFilter ref=\"A1:{lastCol}{dataRows.Count + 1}\"/></worksheet>");
            return sb.ToString();
        }

        private static string BuildPlainWorksheetXml(List<string[]> rows, bool isGuide)
        {
            var sb = new StringBuilder(4096);
            sb.Append($"<worksheet xmlns=\"{SheetNs}\"><sheetViews><sheetView workbookViewId=\"0\">");
            sb.Append("<pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/>");
            sb.Append("</sheetView></sheetViews><cols>");

            int colCount = rows.Count == 0 ? 1 : rows.Max(r => r.Length);
            for (int c = 0; c < colCount; c++)
            {
                int width = isGuide
                    ? (c == 0 ? 28 : c == 1 ? 22 : c == 2 ? 32 : 84)
                    : (c == 0 ? 32 : c == colCount - 1 ? 56 : 16);
                sb.Append($"<col min=\"{c + 1}\" max=\"{c + 1}\" width=\"{width}\" customWidth=\"1\"/>");
            }
            sb.Append("</cols><sheetData>");

            for (int r = 0; r < rows.Count; r++)
            {
                int rowNum = r + 1;
                string rowAttrs = isGuide && r > 0 ? " ht=\"44\" customHeight=\"1\"" : r == 0 ? " ht=\"24\" customHeight=\"1\"" : "";
                sb.Append($"<row r=\"{rowNum}\"{rowAttrs}>");
                var row = rows[r];
                for (int c = 0; c < row.Length; c++)
                {
                    string val = row[c] ?? "";
                    string cellRef = ColumnName(c + 1) + rowNum;
                    int style = r == 0 ? 2 : (isGuide ? 1 : 0);
                    if (!isGuide && r > 0 && c >= 9 && c <= 15 &&
                        double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out double num) &&
                        !double.IsNaN(num) && !double.IsInfinity(num))
                    {
                        sb.Append($"<c r=\"{cellRef}\" s=\"{style}\"><v>{num.ToString("G15", CultureInfo.InvariantCulture)}</v></c>");
                    }
                    else
                    {
                        sb.Append($"<c r=\"{cellRef}\" s=\"{style}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{XmlEscape(val)}</t></is></c>");
                    }
                }
                sb.Append("</row>");
            }

            sb.Append("</sheetData></worksheet>");
            return sb.ToString();
        }

        private static void WriteUtf8BomCsv(string path, List<string> columns, List<string[]> rows)
        {
            var sb = new StringBuilder();
            sb.AppendLine(string.Join(",", columns.Select(c => CsvQuote(TrialFieldCatalog.Describe(c).ChineseLabel))));
            foreach (var row in rows)
            {
                sb.AppendLine(string.Join(",", row.Select(CsvQuote)));
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        }

        private static string CsvQuote(string value)
        {
            string s = value ?? "";
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }

        private static string XmlEscape(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var sb = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (char.IsSurrogatePair(text, i))
                {
                    sb.Append(ch).Append(text[++i]);
                    continue;
                }
                if (ch == '\t' || ch == '\n' || ch == '\r' || (ch >= 0x20 && ch <= 0xD7FF) || (ch >= 0xE000 && ch <= 0xFFFD))
                    sb.Append(ch);
            }
            return SecurityElement.Escape(sb.ToString());
        }

        private static string BuildContentTypes(int sheetCount)
        {
            var sb = new StringBuilder();
            sb.Append("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">");
            sb.Append("<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>");
            sb.Append("<Default Extension=\"xml\" ContentType=\"application/xml\"/>");
            sb.Append("<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>");
            for (int i = 1; i <= sheetCount; i++)
                sb.Append($"<Override PartName=\"/xl/worksheets/sheet{i}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
            sb.Append("<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>");
            sb.Append("</Types>");
            return sb.ToString();
        }

        private static string BuildRelationships(string kind, params string[] targets)
        {
            var sb = new StringBuilder();
            sb.Append("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
            for (int i = 0; i < targets.Length; i++)
                sb.Append($"<Relationship Id=\"rId{i + 1}\" Type=\"{RelNs}/{kind}\" Target=\"{targets[i]}\"/>");
            sb.Append("</Relationships>");
            return sb.ToString();
        }

        private static string BuildWorkbookXml(string[] sheetNames)
        {
            var sb = new StringBuilder();
            sb.Append($"<workbook xmlns=\"{SheetNs}\" xmlns:r=\"{RelNs}\"><sheets>");
            for (int i = 0; i < sheetNames.Length; i++)
                sb.Append($"<sheet name=\"{XmlEscape(sheetNames[i])}\" sheetId=\"{i + 1}\" r:id=\"rId{i + 1}\"/>");
            sb.Append("</sheets></workbook>");
            return sb.ToString();
        }

        private static string BuildWorkbookRels(int sheetCount)
        {
            var sb = new StringBuilder();
            sb.Append("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
            for (int i = 1; i <= sheetCount; i++)
                sb.Append($"<Relationship Id=\"rId{i}\" Type=\"{RelNs}/worksheet\" Target=\"worksheets/sheet{i}.xml\"/>");
            sb.Append($"<Relationship Id=\"rId{sheetCount + 1}\" Type=\"{RelNs}/styles\" Target=\"styles.xml\"/>");
            sb.Append("</Relationships>");
            return sb.ToString();
        }

        private static string BuildStylesXml()
        {
            return $"<styleSheet xmlns=\"{SheetNs}\">" +
                   "<fonts count=\"2\"><font><sz val=\"11\"/><name val=\"Microsoft YaHei UI\"/></font>" +
                   "<font><b/><sz val=\"11\"/><color rgb=\"FF183A40\"/><name val=\"Microsoft YaHei UI\"/></font></fonts>" +
                   "<fills count=\"3\"><fill><patternFill patternType=\"none\"/></fill>" +
                   "<fill><patternFill patternType=\"gray125\"/></fill>" +
                   "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFE8F2EE\"/><bgColor indexed=\"64\"/></patternFill></fill></fills>" +
                   "<borders count=\"1\"><border/></borders><cellStyleXfs count=\"1\"><xf/></cellStyleXfs>" +
                   "<cellXfs count=\"3\">" +
                   "<xf xfId=\"0\"/>" +
                   "<xf xfId=\"0\" applyAlignment=\"1\"><alignment wrapText=\"1\" vertical=\"center\"/></xf>" +
                   "<xf xfId=\"0\" fontId=\"1\" fillId=\"2\" applyFont=\"1\" applyFill=\"1\" applyAlignment=\"1\"><alignment vertical=\"center\"/></xf>" +
                   "</cellXfs><cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles></styleSheet>";
        }

        private static void WriteZipEntry(ZipArchive zip, string entryName, string content)
        {
            var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
            using (var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false)))
            {
                writer.Write(content);
            }
        }
    }
}
