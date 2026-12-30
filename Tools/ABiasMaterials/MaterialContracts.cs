using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ABiasMaterials
{
    public sealed class DatasetUpdateRequest
    {
        public string LibraryDirectory { get; set; }
        public string DatasetId { get; set; }
        public int ExpectedVersion { get; set; }
        public string ReplacementCsv { get; set; }
        public IReadOnlyList<ImageReplacement> ImageReplacements { get; set; }
    }

    public sealed class ImageReplacement
    {
        public string RelativePath { get; set; }
        public string SourceFile { get; set; }
    }

    public sealed class DatasetExportRequest
    {
        public string LibraryDirectory { get; set; }
        public string DatasetId { get; set; }
        public int Version { get; set; }
        public string DestinationDirectory { get; set; }
    }

    public sealed class DatasetRevision
    {
        public string DatasetId { get; set; }
        public int Version { get; set; }
        public string DirectoryPath { get; set; }
    }

    /// <summary>Reserved for version-checked edits and exporting a specific immutable revision.</summary>
    public interface IDatasetMaintenance
    {
        Task<DatasetRevision> UpdateDatasetAsync(DatasetUpdateRequest request, CancellationToken cancellationToken);
        Task<string> ExportDatasetAsync(DatasetExportRequest request, CancellationToken cancellationToken);
    }
}
