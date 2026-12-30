using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ABiasMaterials
{
    internal enum ImportMode { Dataset, Csv, Images }

    internal sealed class ImportRequest
    {
        public ImportRequest(ImportMode mode, string csvFile, string imageDirectory, string[] imageFiles, string destination)
        {
            Mode = mode;
            CsvFile = csvFile;
            ImageDirectory = imageDirectory;
            ImageFiles = imageFiles;
            Destination = destination;
        }

        public ImportMode Mode { get; }
        public string CsvFile { get; }
        public string ImageDirectory { get; }
        public string[] ImageFiles { get; }
        public string Destination { get; }
    }

    internal sealed class ImportOutcome
    {
        public string DirectoryPath { get; set; }
        public int TrialCount { get; set; }
        public int ImageCount { get; set; }
        public List<string> Issues { get; } = new List<string>();
    }

    internal static class MaterialImporter
    {
        private const int MaxCsvSize = 8 * 1024 * 1024;
        private const int MaxImageSize = 32 * 1024 * 1024;
        private const int MaxImageSide = 4096;

        public static CsvTable PreviewCsv(string path, bool requireExperiment)
        {
            return CsvTable.Parse(ReadLimited(path, MaxCsvSize), requireExperiment);
        }

        public static BitmapSource PreviewImage(string path)
        {
            var bytes = ReadLimited(path, MaxImageSize);
            using (var stream = new MemoryStream(bytes, false))
            {
                BitmapFrame frame = OpenImageFrame(path, stream);
                double scale = Math.Min(1, 360.0 / Math.Max(frame.PixelWidth, frame.PixelHeight));
                var reduced = new TransformedBitmap(frame, new ScaleTransform(scale, scale));
                var pixels = new FormatConvertedBitmap(reduced, PixelFormats.Bgra32, null, 0);
                int stride = pixels.PixelWidth * 4;
                var buffer = new byte[stride * pixels.PixelHeight];
                pixels.CopyPixels(buffer, stride, 0);
                var preview = BitmapSource.Create(pixels.PixelWidth, pixels.PixelHeight, 96, 96,
                    PixelFormats.Bgra32, null, buffer, stride);
                preview.Freeze();
                return preview;
            }
        }

        public static ImportOutcome Import(ImportRequest request)
        {
            var outcome = new ImportOutcome();
            string staging = null;
            string library = null;
            try
            {
                bool isDataset = request.Mode == ImportMode.Dataset;
                byte[] csv = null;
                CsvTable table = null;
                if (request.Mode != ImportMode.Images)
                {
                    csv = ReadLimited(request.CsvFile, MaxCsvSize);
                    table = CsvTable.Parse(csv, isDataset);
                    outcome.TrialCount = table.Rows.Count;
                }

                library = Path.GetFullPath(request.Destination);
                if (!isDataset)
                    library = Path.Combine(library, "Inbox", request.Mode == ImportMode.Csv ? "CSV" : "Images");
                Directory.CreateDirectory(library);
                string id = Guid.NewGuid().ToString("D");
                staging = Path.Combine(library, ".incoming-" + id);
                string writes = isDataset ? Path.Combine(staging, "1") : staging;
                Directory.CreateDirectory(writes);

                if (csv != null)
                    File.WriteAllBytes(Path.Combine(writes, isDataset ? "trials.csv" : Path.GetFileName(request.CsvFile)), csv);
                if (isDataset)
                    CopyDatasetImages(table, request.ImageDirectory, Path.Combine(writes, "images"), outcome);
                else if (request.Mode == ImportMode.Images)
                    CopyIndividualImages(request.ImageFiles, writes, outcome);

                if (outcome.Issues.Count > 0)
                    return outcome;
                if (isDataset)
                    WriteManifest(writes, id, table, outcome.ImageCount);
                string published = Path.Combine(library, id);
                Directory.Move(staging, published);
                staging = null;
                outcome.DirectoryPath = isDataset ? Path.Combine(published, "1") : published;
            }
            catch (Exception error) when (IsFileError(error))
            {
                outcome.Issues.Add(error.Message);
            }
            finally
            {
                if (staging != null && string.Equals(Path.GetDirectoryName(staging), library, StringComparison.OrdinalIgnoreCase)
                    && Path.GetFileName(staging).StartsWith(".incoming-", StringComparison.Ordinal))
                {
                    try
                    {
                        if (Directory.Exists(staging))
                            Directory.Delete(staging, true);
                    }
                    catch (Exception error) when (IsFileError(error))
                    {
                        outcome.Issues.Add($"临时文件夹未能清理：{staging}。{error.Message}");
                    }
                }
            }
            return outcome;
        }

        private static void CopyDatasetImages(CsvTable table, string sourceRoot, string output, ImportOutcome outcome)
        {
            var visits = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var image in table.Rows.SelectMany(row => row.Images))
            {
                if (visits.TryGetValue(image.Path, out string earlier))
                {
                    if (!string.Equals(image.Path, earlier, StringComparison.Ordinal))
                        outcome.Issues.Add($"{image.Location}：图片路径的大小写与 {earlier} 不一致。");
                    continue;
                }
                visits.Add(image.Path, image.Path);
                string relative = image.Path.Replace('/', Path.DirectorySeparatorChar);
                CopyCheckedImage(Path.Combine(sourceRoot, relative), Path.Combine(output, relative),
                    $"{image.Location}：{image.Path}", outcome);
            }
        }

        private static void CopyIndividualImages(string[] sources, string output, ImportOutcome outcome)
        {
            if (sources.Length == 0)
            {
                outcome.Issues.Add("请至少选择一张 PNG 或 JPEG 图片。");
                return;
            }
            foreach (var group in sources.GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
            {
                if (group.Count() > 1)
                {
                    outcome.Issues.Add($"选中的图片有同名文件 {group.Key}。请先区分文件名再导入。");
                    continue;
                }
                CopyCheckedImage(group.First(), Path.Combine(output, group.Key), group.Key, outcome);
            }
        }

        private static void CopyCheckedImage(string source, string output, string label, ImportOutcome outcome)
        {
            try
            {
                var bytes = ReadLimited(source, MaxImageSize);
                using (var stream = new MemoryStream(bytes, false))
                {
                    var frame = OpenImageFrame(source, stream);
                    var pixels = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
                    int stride = frame.PixelWidth * 4;
                    pixels.CopyPixels(new byte[stride * frame.PixelHeight], stride, 0);
                }
                Directory.CreateDirectory(Path.GetDirectoryName(output));
                File.WriteAllBytes(output, bytes);
                outcome.ImageCount++;
            }
            catch (Exception error) when (IsFileError(error))
            {
                outcome.Issues.Add($"{label}，{error.Message}");
            }
        }

        private static byte[] ReadLimited(string path, int limit)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new InvalidDataException("请选择要读取的文件。");
            using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                long size = input.Length;
                if (size <= 0 || size > limit)
                    throw new InvalidDataException($"文件不能为空，大小最多为 {limit / (1024 * 1024)} MiB。");
                using (var reader = new BinaryReader(input))
                {
                    byte[] bytes = reader.ReadBytes((int)size);
                    if (bytes.Length != size)
                        throw new EndOfStreamException("读取时文件发生变化。请重新选择文件。");
                    return bytes;
                }
            }
        }

        private static BitmapFrame OpenImageFrame(string path, Stream stream)
        {
            string extension = Path.GetExtension(path);
            if (!CsvTable.IsImageExtension(extension))
                throw new InvalidDataException("图片须为 PNG、JPG 或 JPEG。");
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnDemand);
            bool png = string.Equals(extension, ".png", StringComparison.OrdinalIgnoreCase);
            if (png && !(decoder is PngBitmapDecoder) || !png && !(decoder is JpegBitmapDecoder))
                throw new InvalidDataException("图片内容与文件后缀不一致。");
            BitmapFrame frame = decoder.Frames.FirstOrDefault();
            if (frame == null || frame.PixelWidth <= 0 || frame.PixelHeight <= 0 ||
                frame.PixelWidth > MaxImageSide || frame.PixelHeight > MaxImageSide)
                throw new InvalidDataException($"图片宽高均须在 1 至 {MaxImageSide} 像素之间。");
            return frame;
        }

        private static void WriteManifest(string output, string id, CsvTable table, int imageCount)
        {
            var manifest = new DatasetManifest
            {
                DatasetId = id,
                ExperimentType = table.ExperimentType,
                TrialCount = table.Rows.Count,
                ImageCount = imageCount
            };
            using (var stream = File.Create(Path.Combine(output, "dataset.json")))
                new DataContractJsonSerializer(typeof(DatasetManifest)).WriteObject(stream, manifest);
        }

        internal static bool IsFileError(Exception error)
        {
            return error is IOException || error is InvalidDataException || error is UnauthorizedAccessException || error is ArgumentException ||
                error is NotSupportedException || error is FormatException || error is COMException;
        }

        [DataContract]
        private sealed class DatasetManifest
        {
            [DataMember(Name = "schemaVersion")] public int SchemaVersion { get; set; } = 1;
            [DataMember(Name = "datasetId")] public string DatasetId { get; set; }
            [DataMember(Name = "version")] public int Version { get; set; } = 1;
            [DataMember(Name = "experimentType")] public string ExperimentType { get; set; }
            [DataMember(Name = "csvFile")] public string CsvFile { get; set; } = "trials.csv";
            [DataMember(Name = "imageDirectory")] public string ImageDirectory { get; set; } = "images";
            [DataMember(Name = "trialCount")] public int TrialCount { get; set; }
            [DataMember(Name = "imageCount")] public int ImageCount { get; set; }
        }
    }
}
