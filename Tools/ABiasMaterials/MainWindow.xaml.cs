using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace ABiasMaterials
{
    public partial class MainWindow : Window
    {
        private bool ready;
        private bool importing;
        private int previewRevision;
        private int imageRevision;
        private string[] selectedImages = Array.Empty<string>();
        private string savedFolder;
        private CsvTable currentTable;

        public MainWindow()
        {
            InitializeComponent();
            DestinationPath.Text = LocalInstallation.GetLibrary();
            ready = true;
            Mode.SelectedIndex = 0;
        }

        private ImportMode CurrentMode => (ImportMode)Math.Max(0, Mode.SelectedIndex);

        private async void ChangeMode(object sender, SelectionChangedEventArgs args)
        {
            if (!ready)
                return;
            var mode = CurrentMode;
            CsvPanel.Visibility = mode == ImportMode.Images ? Visibility.Collapsed : Visibility.Visible;
            ImageRootPanel.Visibility = mode == ImportMode.Dataset ? Visibility.Visible : Visibility.Collapsed;
            ImageFilesPanel.Visibility = mode == ImportMode.Images ? Visibility.Visible : Visibility.Collapsed;
            ModeHint.Text = mode == ImportMode.Dataset
                ? "选取 Unity 格式的试次表与图片根目录，保存 UE 可读取的材料包。"
                : mode == ImportMode.Csv
                    ? "将单份 UTF-8 CSV 保存到材料库的待整理区。"
                    : "可同时选多张图片，保存到材料库的待整理区。";
            PreviewHeading.Text = mode == ImportMode.Images ? "图片文件" : "试次表预览";
            await RefreshPreview();
        }

        private async void ChooseCsv(object sender, RoutedEventArgs args)
        {
            var dialog = new OpenFileDialog
            {
                Title = "选择 CSV 表格",
                Filter = "CSV 表格 (*.csv)|*.csv",
                FileName = string.IsNullOrWhiteSpace(CsvPath.Text) ? "" : Path.GetFileName(CsvPath.Text)
            };
            if (!string.IsNullOrWhiteSpace(CsvPath.Text))
                dialog.InitialDirectory = Path.GetDirectoryName(CsvPath.Text);
            if (dialog.ShowDialog(this) != true)
                return;

            CsvPath.Text = dialog.FileName;
            if (string.IsNullOrWhiteSpace(ImageRootPath.Text))
            {
                var parent = Directory.GetParent(dialog.FileName)?.Parent;
                if (parent != null)
                {
                    string unityImages = Path.Combine(parent.FullName, "Assets", "StreamingAssets", "TestImg");
                    if (Directory.Exists(unityImages))
                        ImageRootPath.Text = unityImages;
                }
            }
            await RefreshPreview();
        }

        private async void ChooseImageRoot(object sender, RoutedEventArgs args)
        {
            string selection = ChooseFolder("选择 CSV 图片引用所对应的根目录。", ImageRootPath.Text);
            if (selection != null)
            {
                ImageRootPath.Text = selection;
                await RefreshImages();
                SetStatus("图片目录已选择。可以检查并导入。");
            }
            UpdateImportButton();
        }

        private async void ChooseImages(object sender, RoutedEventArgs args)
        {
            var dialog = new OpenFileDialog
            {
                Title = "选择图片，可多选",
                Filter = "PNG 或 JPEG 图片 (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg",
                Multiselect = true
            };
            if (dialog.ShowDialog(this) != true)
                return;
            selectedImages = dialog.FileNames;
            ImageFileSummary.Text = $"已选 {selectedImages.Length} 张图片";
            await RefreshPreview();
        }

        private void ChooseDestination(object sender, RoutedEventArgs args)
        {
            string selection = ChooseFolder("选择 ABias 材料的保存目录。", DestinationPath.Text);
            if (selection == null)
                return;
            DestinationPath.Text = selection;
            TryRememberDestination();
            UpdateImportButton();
        }

        private static string ChooseFolder(string description, string initial)
        {
            using (var dialog = new Forms.FolderBrowserDialog
            {
                Description = description,
                SelectedPath = Directory.Exists(initial) ? initial : "",
                ShowNewFolderButton = true
            })
                return dialog.ShowDialog() == Forms.DialogResult.OK ? dialog.SelectedPath : null;
        }

        private async Task RefreshPreview()
        {
            int revision = ++previewRevision;
            ImportMode mode = CurrentMode;
            currentTable = null;
            UpdateImportButton();
            Issues.Visibility = Visibility.Collapsed;
            PreviewGrid.ItemsSource = null;
            PreviewGrid.Columns.Clear();
            Summary.Text = "";
            EmptyTable.Text = mode == ImportMode.Images ? "选择图片后查看文件列表" : "选择 CSV 后预览表头和试次";
            EmptyTable.Visibility = Visibility.Visible;
            EmptyImages.Visibility = Visibility.Visible;

            if (mode == ImportMode.Images && selectedImages.Length > 0)
            {
                AddColumn("文件名", "FileName", 220);
                AddColumn("来源目录", "Directory", DataGridLength.SizeToCells);
                PreviewGrid.ItemsSource = selectedImages.Select(path => new FilePreview(path)).ToArray();
                Summary.Text = $"{selectedImages.Length} 张图片";
                EmptyTable.Visibility = Visibility.Collapsed;
            }
            else if (mode != ImportMode.Images && !string.IsNullOrWhiteSpace(CsvPath.Text))
            {
                string selectedCsv = CsvPath.Text;
                try
                {
                    var table = await Task.Run(() => MaterialImporter.PreviewCsv(selectedCsv, mode == ImportMode.Dataset));
                    if (revision != previewRevision)
                        return;
                    currentTable = table;
                    AddColumn("行号", "Line", 52);
                    for (int i = 0; i < table.Headers.Length; i++)
                        AddColumn(table.Headers[i], $"Cells[{i}]", table.Rows.Any() && table.Rows[0].Images.Count > i ? 178 : 104);
                    PreviewGrid.ItemsSource = table.Rows;
                    Summary.Text = $"{table.DisplayType}　{table.Rows.Count} 行";
                    EmptyTable.Visibility = table.Rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                    EmptyTable.Text = "此文件只有表头";
                }
                catch (Exception error) when (MaterialImporter.IsFileError(error))
                {
                    if (revision != previewRevision)
                        return;
                    EmptyTable.Text = "请修正下方的问题或重新选择 CSV";
                    ShowIssues(new[] { error.Message });
                    SetStatus("无法预览此 CSV。", true);
                    await RefreshImages();
                    UpdateImportButton();
                    return;
                }
            }
            if (PreviewGrid.Items.Count > 0)
                PreviewGrid.SelectedIndex = 0;
            else
                await RefreshImages();
            UpdateImportButton();
            SetStatus(ImportButton.IsEnabled ? "准备好后，选择「检查并导入」。" :
                mode == ImportMode.Images ? "请选择要导入的图片。" : "请选择 CSV 和所需的图片目录。");
        }

        private void AddColumn(string label, string property, DataGridLength width)
        {
            PreviewGrid.Columns.Add(new DataGridTextColumn
            {
                Header = label,
                Binding = new Binding(property),
                Width = width
            });
        }

        private async void ChangePreviewRow(object sender, SelectionChangedEventArgs args)
        {
            if (ready)
                await RefreshImages();
        }

        private async Task RefreshImages()
        {
            int revision = ++imageRevision;
            var images = new List<(string File, string Label)>();
            if (CurrentMode == ImportMode.Dataset && currentTable != null &&
                PreviewGrid.SelectedItem is CsvRow row && !string.IsNullOrWhiteSpace(ImageRootPath.Text))
            {
                for (int i = 0; i < row.Images.Count; i++)
                {
                    string name = row.Images[i].Path;
                    images.Add((Path.Combine(ImageRootPath.Text, name), $"{currentTable.Headers[i]}  {name}"));
                }
            }
            else if (CurrentMode == ImportMode.Images && PreviewGrid.SelectedItem is FilePreview file)
                images.Add((file.FullPath, file.FileName));

            ImageTiles.ItemsSource = null;
            EmptyImages.Text = CurrentMode == ImportMode.Csv
                ? "切换到「实验材料包」或「图片文件」可预览图片。"
                : "选择一行并提供图片后预览。";
            EmptyImages.Visibility = Visibility.Visible;
            if (images.Count == 0)
                return;
            var tiles = await Task.Run(() => images.Select(image =>
            {
                try { return new ImageTile(image.Label, MaterialImporter.PreviewImage(image.File), null); }
                catch (Exception error) when (MaterialImporter.IsFileError(error))
                {
                    return new ImageTile(image.Label, null, File.Exists(image.File) ? "图片无法预览" : "找不到图片");
                }
            }).ToArray());
            if (revision != imageRevision)
                return;
            ImageTiles.ItemsSource = tiles;
            EmptyImages.Visibility = Visibility.Collapsed;
        }

        private void UpdateImportButton()
        {
            bool hasSource = CurrentMode == ImportMode.Images
                ? selectedImages.Length > 0
                : currentTable != null && (CurrentMode == ImportMode.Csv || !string.IsNullOrWhiteSpace(ImageRootPath.Text));
            ImportButton.IsEnabled = !importing && hasSource && !string.IsNullOrWhiteSpace(DestinationPath.Text);
        }

        private async void ImportFiles(object sender, RoutedEventArgs args)
        {
            var request = new ImportRequest(CurrentMode, CsvPath.Text, ImageRootPath.Text, selectedImages, DestinationPath.Text);
            importing = true;
            InputPanel.IsEnabled = false;
            Issues.Visibility = Visibility.Collapsed;
            OpenResult.IsEnabled = false;
            savedFolder = null;
            SetStatus("正在检查并复制所选文件…");
            try
            {
                var outcome = await Task.Run(() => MaterialImporter.Import(request));
                if (outcome.Issues.Count > 0)
                {
                    ShowIssues(outcome.Issues);
                    SetStatus($"导入未完成，发现 {outcome.Issues.Count} 个问题。", true);
                    return;
                }
                savedFolder = outcome.DirectoryPath;
                OpenResult.IsEnabled = true;
                TryRememberDestination();
                string details = request.Mode == ImportMode.Dataset ? $"{outcome.TrialCount} 条试次，{outcome.ImageCount} 张图片" :
                    request.Mode == ImportMode.Csv ? $"1 份 CSV，{outcome.TrialCount} 行" : $"{outcome.ImageCount} 张图片";
                SetStatus($"已导入 {details}。可打开保存位置查看。");
            }
            finally
            {
                importing = false;
                InputPanel.IsEnabled = true;
                UpdateImportButton();
            }
        }

        protected override void OnClosing(CancelEventArgs args)
        {
            if (importing)
            {
                args.Cancel = true;
                SetStatus("请等本次导入结束后再关闭。");
            }
            base.OnClosing(args);
        }

        private void ShowIssues(IEnumerable<string> issues)
        {
            Issues.ItemsSource = issues;
            Issues.Visibility = Visibility.Visible;
        }

        private void SetStatus(string message, bool error = false)
        {
            Status.Text = message;
            Status.Foreground = new SolidColorBrush(error ? Color.FromRgb(139, 52, 40) : Color.FromRgb(24, 58, 64));
        }

        private void TryRememberDestination()
        {
            try { LocalInstallation.RememberLibrary(DestinationPath.Text); }
            catch (Exception error) when (MaterialImporter.IsFileError(error))
            {
                // The current selection still works when the user's preferences are read-only.
            }
        }

        private void OpenSavedFolder(object sender, RoutedEventArgs args)
        {
            if (Directory.Exists(savedFolder))
                Process.Start("explorer.exe", "\"" + savedFolder + "\"");
            else
                SetStatus("找不到保存的文件夹。", true);
        }

        private void InstallToComputer(object sender, RoutedEventArgs args)
        {
            try
            {
                string installed = LocalInstallation.Install(DestinationPath.Text);
                SetStatus("已安装。下次可从 Windows 开始菜单打开「ABias 实验材料」。");
                Status.ToolTip = installed;
            }
            catch (Exception error) when (MaterialImporter.IsFileError(error))
            {
                ShowIssues(new[] { error.Message });
                SetStatus("安装未完成。当前程序仍可直接使用。", true);
            }
        }

        private void ShowUpdate(object sender, RoutedEventArgs args)
        {
            MessageBox.Show(this, "修改已预留。后续可选择材料包和版本，替换 CSV 或其中的图片。",
                "修改材料", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void ShowExport(object sender, RoutedEventArgs args)
        {
            MessageBox.Show(this, "导出已预留。后续可选择材料包的指定版本和保存位置。",
                "导出材料", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private sealed class FilePreview
        {
            public FilePreview(string path) => FullPath = path;
            public string FullPath { get; }
            public string FileName => Path.GetFileName(FullPath);
            public string Directory => Path.GetDirectoryName(FullPath);
        }

        private sealed class ImageTile
        {
            public ImageTile(string label, BitmapSource bitmap, string hint)
            {
                Label = label;
                Bitmap = bitmap;
                Hint = hint;
            }
            public string Label { get; }
            public BitmapSource Bitmap { get; }
            public string Hint { get; }
        }
    }
}
