using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;

namespace ABiasMaterials
{
    internal static class SubjectRosterService
    {
        private const string MetadataFileName = "abias_export_metadata.json";

        public static List<SubjectRecord> ImportRosterCsv(string csvPath)
        {
            if (string.IsNullOrWhiteSpace(csvPath) || !File.Exists(csvPath))
                throw new FileNotFoundException("找不到指定的被试名单 CSV 文件。", csvPath);

            byte[] bytes = File.ReadAllBytes(csvPath);
            string text = TrialCsvReader.DecodeCsvText(bytes);
            var records = TrialCsvReader.ParseRecords(text);
            if (records.Count < 2)
                throw new InvalidDataException("被试名单 CSV 至少需要表头和一条被试记录。");

            string[] headers = records[0].Cells.Select(h => h.Trim()).ToArray();
            int uidCol = FindColumn(headers, "被试编号", "UID", "SubjectUID", "编号", "ID", "序号");
            int studentCol = FindColumn(headers, "学号", "StudentId", "StudentID", "工号");
            int phoneCol = FindColumn(headers, "电话号码", "电话", "手机号", "手机", "联系方式", "Phone");
            int groupCol = FindColumn(headers, "组别", "分组", "实验组别", "Group");

            if (uidCol < 0 && studentCol < 0 && phoneCol < 0 && groupCol < 0)
            {
                throw new InvalidDataException("未识别到被试信息列。请确保表头包含「被试编号/UID」「学号」「电话号码」「组别」中的至少一项。");
            }

            var list = new List<SubjectRecord>();
            for (int r = 1; r < records.Count; r++)
            {
                var cells = records[r].Cells;
                string GetCell(int col) => col >= 0 && col < cells.Length ? cells[col].Trim() : "";

                var rec = new SubjectRecord
                {
                    SubjectUID = GetCell(uidCol),
                    StudentId = GetCell(studentCol),
                    Phone = GetCell(phoneCol),
                    Group = GetCell(groupCol)
                };
                if (string.IsNullOrEmpty(rec.SubjectUID) && string.IsNullOrEmpty(rec.StudentId) &&
                    string.IsNullOrEmpty(rec.Phone) && string.IsNullOrEmpty(rec.Group))
                {
                    continue;
                }
                if (string.IsNullOrEmpty(rec.SubjectUID) && !string.IsNullOrEmpty(rec.StudentId))
                {
                    rec.SubjectUID = rec.StudentId;
                }
                list.Add(rec);
            }

            if (list.Count == 0)
                throw new InvalidDataException("被试名单中没有有效数据行。");
            return list;
        }

        public static ExportWorkspaceMetadata LoadMetadata(string workspaceDir, out bool loadFailed)
        {
            loadFailed = false;
            try
            {
                string path = Path.Combine(workspaceDir, MetadataFileName);
                using (var stream = File.OpenRead(path))
                {
                    var serializer = new DataContractJsonSerializer(typeof(ExportWorkspaceMetadata));
                    var loaded = serializer.ReadObject(stream) as ExportWorkspaceMetadata;
                    if (loaded == null || loaded.SchemaVersion != 1 ||
                        loaded.Roster == null || loaded.Sessions == null ||
                        loaded.Roster.Any(r => r == null) ||
                        loaded.Sessions.Any(m => m == null || string.IsNullOrWhiteSpace(m.FileName)))
                        throw new InvalidDataException("仓库元数据格式无效。");
                    return loaded;
                }
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            catch (Exception)
            {
                loadFailed = true;
            }
            return new ExportWorkspaceMetadata();
        }

        public static void SaveMetadata(string workspaceDir, ExportWorkspaceMetadata metadata)
        {
            if (string.IsNullOrWhiteSpace(workspaceDir) || metadata == null)
                return;

            Directory.CreateDirectory(workspaceDir);
            string path = Path.Combine(workspaceDir, MetadataFileName);
            string temp = path + ".tmp";
            using (var stream = File.Create(temp))
            {
                new DataContractJsonSerializer(typeof(ExportWorkspaceMetadata)).WriteObject(stream, metadata);
            }
            if (File.Exists(path))
                File.Replace(temp, path, null);
            else
                File.Move(temp, path);
        }

        private static int FindColumn(string[] headers, params string[] candidates)
        {
            foreach (string candidate in candidates)
            {
                for (int i = 0; i < headers.Length; i++)
                {
                    if (string.Equals(headers[i], candidate, StringComparison.OrdinalIgnoreCase))
                        return i;
                }
            }
            foreach (string candidate in candidates)
            {
                for (int i = 0; i < headers.Length; i++)
                {
                    if (!candidate.Equals("ID", StringComparison.OrdinalIgnoreCase) &&
                        !candidate.Equals("UID", StringComparison.OrdinalIgnoreCase) &&
                        headers[i].IndexOf(candidate, StringComparison.OrdinalIgnoreCase) >= 0)
                        return i;
                }
            }
            return -1;
        }
    }
}
