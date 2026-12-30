using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Data;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace ABiasMaterials
{
    public partial class MainWindow : Window
    {
        private GlassWindowHelper glass;
        private bool desktopBackdrop;
        private bool ready;
        private bool importing;
        private bool pushBusy;
        private bool exportBusy;
        private bool changingAllSelections;
        private bool layoutUpdateScheduled;
        private bool exportWorkspaceLoaded;
        private bool exportMetadataLoadFailed;
        private string loadedWorkspaceRoot;
        private TrialFilterSettings activeFilter = new TrialFilterSettings();
        private bool inExportMode;
        private bool inParamsMode;
        private int usbRefreshRevision;
        private int previewRevision;
        private int imageRevision;
        private string[] selectedImages = Array.Empty<string>();
        private string savedFolder;
        private CsvTable currentTable;
        private bool imageRootAutoInferred;

        // Export workspace state
        private readonly ObservableCollection<TrialSessionItem> sessions = new ObservableCollection<TrialSessionItem>();
        private readonly ObservableCollection<SubjectRecord> roster = new ObservableCollection<SubjectRecord>();
        private readonly WirelessReceiverServer wirelessServer = new WirelessReceiverServer();
        private ExportWorkspaceMetadata exportMetadata = new ExportWorkspaceMetadata();
        private string lastExportOutputDir;
        private List<PicoDeviceInfo> detectedDevices = new List<PicoDeviceInfo>();

        // Expose the named visual across the GlassCard template namescope.
        public FrameworkElement GlassSource => BackdropSource;
        private bool IsBusy => importing || exportBusy || pushBusy;

        public MainWindow()
        {
            InitializeComponent();
            WindowContent.SizeChanged += (s, e) =>
            {
                double width = e.NewSize.Width;
                HeaderWordmark.Visibility = width < 1050 ? Visibility.Collapsed : Visibility.Visible;
                NavigationStrip.MaxWidth = Math.Max(300, width - 460);
                ParamsFooterButtons.MaxWidth = Math.Max(360, width - 265);
            };
            Width = Math.Min(Width, SystemParameters.WorkArea.Width);
            Height = Math.Min(Height, SystemParameters.WorkArea.Height);
            StateChanged += (s, e) => UpdateWindowLayout();
            DpiChanged += (s, e) => ScheduleWindowLayoutUpdate();
            LocationChanged += (s, e) => ScheduleWindowLayoutUpdate();
            DestinationPath.Text = LocalInstallation.GetLibrary();
            LoadExperimentConfig();
            TimingPanel.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler(RefreshTimeline));
            ExportDirBox.Text = LocalInstallation.GetExportWorkspace();
            PairCodeBox.Text = WirelessReceiverServer.GenerateRandomPairCode();
            SessionsGrid.ItemsSource = sessions;
            RosterCombo.ItemsSource = roster;

            wirelessServer.FileReceived += OnWirelessFileReceived;
            wirelessServer.LogMessage += OnWirelessLogMessage;

            ready = true;
            Mode.SelectedIndex = 0;
            TryReloadPublishedDatasets(null, out _, out _);
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            glass = new GlassWindowHelper(this, CanvasLayer);
            glass.RegisterSessionNotification();
            glass.LayoutChanged += ScheduleWindowLayoutUpdate;
            glass.GlassChanged += ApplyBackdrop;
            UpdateWindowLayout();
        }

        protected override void OnClosed(EventArgs e)
        {
            if (glass != null)
            {
                glass.LayoutChanged -= ScheduleWindowLayoutUpdate;
                glass.GlassChanged -= ApplyBackdrop;
                glass.Dispose();
                glass = null;
            }
            base.OnClosed(e);
        }

        private void ToggleBackdrop(object sender, RoutedEventArgs args)
        {
            desktopBackdrop = !desktopBackdrop;
            ApplyBackdrop();
        }

        private void ApplyBackdrop()
        {
            bool fallback = desktopBackdrop && glass?.IsGlassEnabled != true;
            BackdropSource.Visibility = desktopBackdrop ? Visibility.Collapsed : Visibility.Visible;
            ChampagneLight.Visibility = fallback ? Visibility.Visible : Visibility.Collapsed;
            ThemeBackdropButton.SetResourceReference(ForegroundProperty, desktopBackdrop ? "StatusDotBrush" : "PaperBrush");
            ThemeBackdropButton.ToolTip = "切换磨砂背景：Sunstill 暖影百叶 / 桌面实时穿透\n当前：" +
                (!desktopBackdrop ? "Sunstill 暖影百叶" : fallback ? "香槟柔光" : "桌面实时穿透");
        }

        private void UpdateWindowLayout()
        {
            if (glass == null || WindowState == WindowState.Minimized) return;

            Size workArea;
            if (!glass.TryGetWorkAreaDip(out workArea))
                workArea = SystemParameters.WorkArea.Size;
            double minWidth = Math.Min(960, Math.Max(640, workArea.Width - 24));
            double minHeight = Math.Min(640, Math.Max(460, workArea.Height - 24));
            if (MinWidth != minWidth) MinWidth = minWidth;
            if (MinHeight != minHeight) MinHeight = minHeight;

            bool maximized = WindowState == WindowState.Maximized;
            if (!maximized)
            {
                if (Width > workArea.Width) Width = workArea.Width;
                if (Height > workArea.Height) Height = workArea.Height;
            }

            Thickness targetMargin = maximized ? glass.MaximizedInsets() : new Thickness(0);
            if (!SameThickness(WindowContent.Margin, targetMargin))
                WindowContent.Margin = targetMargin;

            Visibility maximizeVisibility = maximized ? Visibility.Collapsed : Visibility.Visible;
            Visibility restoreVisibility = maximized ? Visibility.Visible : Visibility.Collapsed;
            if (MaximizeIcon.Visibility != maximizeVisibility) MaximizeIcon.Visibility = maximizeVisibility;
            if (RestoreIcon.Visibility != restoreVisibility) RestoreIcon.Visibility = restoreVisibility;
            string maximizeTip = maximized ? "还原" : "最大化";
            if (!Equals(MaximizeButton.ToolTip, maximizeTip)) MaximizeButton.ToolTip = maximizeTip;
        }

        private void ScheduleWindowLayoutUpdate()
        {
            if (layoutUpdateScheduled || glass == null || !ready) return;
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
            layoutUpdateScheduled = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                layoutUpdateScheduled = false;
                UpdateWindowLayout();
            }));
        }

        private static bool SameThickness(Thickness a, Thickness b)
        {
            return a.Left == b.Left && a.Top == b.Top && a.Right == b.Right && a.Bottom == b.Bottom;
        }

        private void MinimizeWindow(object sender, RoutedEventArgs args) => SystemCommands.MinimizeWindow(this);
        private void CloseWindow(object sender, RoutedEventArgs args) => SystemCommands.CloseWindow(this);

        private void ToggleMaximize(object sender, RoutedEventArgs args)
        {
            if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
            else SystemCommands.MaximizeWindow(this);
        }

        private ImportMode CurrentMode => (ImportMode)Math.Max(0, Mode.SelectedIndex);

        #region Original Material Import Workspace

        private async void ChangeMode(object sender, SelectionChangedEventArgs args)
        {
            if (!ready)
                return;
            var mode = CurrentMode;
            CsvPanel.Visibility = mode == ImportMode.Images ? Visibility.Collapsed : Visibility.Visible;
            ImageRootPanel.Visibility = mode == ImportMode.Dataset ? Visibility.Visible : Visibility.Collapsed;
            PicoPlanPanel.Visibility = ImageRootPanel.Visibility;
            ImageFilesPanel.Visibility = mode == ImportMode.Images ? Visibility.Visible : Visibility.Collapsed;
            ModeHint.Text = mode == ImportMode.Dataset
                ? "支持 Excel .xlsx 和 UTF-8 .csv，自动按列名提取点探测 9 列或视觉搜索 8 列。"
                : mode == ImportMode.Csv
                    ? "将 Excel .xlsx 或 UTF-8 .csv 原文件保存到材料库的待整理区。"
                    : "可同时选多张图片，保存到材料库的待整理区。";
            PreviewHeading.Text = mode == ImportMode.Images ? "图片文件" : "试次表预览";
            await RefreshPreview();
        }

        private async void ChooseCsv(object sender, RoutedEventArgs args)
        {
            var dialog = new OpenFileDialog
            {
                Title = "选择试次表（XLSX 或 CSV）",
                Filter = "试次表格 (*.xlsx;*.csv)|*.xlsx;*.csv|Excel 表格 (*.xlsx)|*.xlsx|CSV 表格 (*.csv)|*.csv",
                FileName = string.IsNullOrWhiteSpace(CsvPath.Text) ? "" : Path.GetFileName(CsvPath.Text)
            };
            if (!string.IsNullOrWhiteSpace(CsvPath.Text))
                dialog.InitialDirectory = Path.GetDirectoryName(CsvPath.Text);
            if (dialog.ShowDialog(this) != true)
                return;

            CsvPath.Text = dialog.FileName;
            await RefreshPreview();
        }

        private async void ChooseImageRoot(object sender, RoutedEventArgs args)
        {
            string selection = ChooseFolder("选择试次表图片引用所对应的根目录。", ImageRootPath.Text);
            if (selection != null)
            {
                ImageRootPath.Text = selection;
                imageRootAutoInferred = false;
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
            if (!TryReloadPublishedDatasets(null, out _, out string refreshError))
                SetStatus($"读取已发布材料包列表失败：{refreshError}", true);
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
            EmptyTable.Text = mode == ImportMode.Images ? "选择图片后查看文件列表" : "选择表格后预览表头和试次";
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
                    string existingRoot = ImageRootPath.Text;
                    bool existingRootAutoInferred = imageRootAutoInferred;
                    var (table, root) = await Task.Run(() =>
                    {
                        var preview = MaterialImporter.PreviewCsv(selectedCsv, mode == ImportMode.Dataset);
                        string inferred = mode == ImportMode.Dataset
                            ? InferImageRoot(selectedCsv, existingRoot, existingRootAutoInferred,
                                preview.Rows[0].Images[0].Path)
                            : null;
                        return (preview, inferred);
                    });
                    if (revision != previewRevision)
                        return;
                    if (root != null && existingRoot == ImageRootPath.Text)
                    {
                        ImageRootPath.Text = root;
                        imageRootAutoInferred = existingRootAutoInferred ||
                            !string.Equals(root, existingRoot, StringComparison.OrdinalIgnoreCase);
                    }
                    else if (root == null && existingRootAutoInferred && existingRoot == ImageRootPath.Text &&
                        !string.IsNullOrWhiteSpace(ImageRootPath.Text))
                    {
                        ImageRootPath.Text = "";
                        imageRootAutoInferred = false;
                        UpdateImportButton();
                    }
                    currentTable = table;
                    AddColumn("行号", "Line", 52);
                    int previewColumns = Math.Min(table.Headers.Length, 64);
                    for (int i = 0; i < previewColumns; i++)
                        AddColumn(table.Headers[i], $"Cells[{i}]", table.Rows.Any() && table.Rows[0].Images.Count > i ? 178 : 104);
                    PreviewGrid.ItemsSource = table.Rows;
                    Summary.Text = $"{table.DisplayType}　{table.Rows.Count} 行" +
                        (table.Headers.Length > 64 ? "（仅预览前 64 列，导入保留完整文件）" : "");
                    EmptyTable.Visibility = table.Rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                    EmptyTable.Text = "此文件只有表头";
                }
                catch (Exception error) when (MaterialImporter.IsFileError(error))
                {
                    if (revision != previewRevision)
                        return;
                    EmptyTable.Text = "请修正下方的问题或重新选择表格";
                    ShowIssues(new[] { error.Message });
                    SetStatus("无法预览此表格。", true);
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
                mode == ImportMode.Images ? "请选择要导入的图片。" : "请选择表格和所需的图片目录。");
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
            string root = CurrentMode == ImportMode.Dataset ? ImageRootPath.Text : null;
            var images = new List<(string File, string Label)>();
            if (CurrentMode == ImportMode.Dataset && currentTable != null &&
                PreviewGrid.SelectedItem is CsvRow row && !string.IsNullOrWhiteSpace(root))
            {
                for (int i = 0; i < row.Images.Count; i++)
                {
                    string name = row.Images[i].Path;
                    images.Add((name, $"{currentTable.Headers[i]}  {name}"));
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
                string path = image.File;
                if (root != null && !MaterialImporter.TryResolveImageFile(root, image.File, out path, out _))
                    return new ImageTile(image.Label, null, "找不到图片");
                try { return new ImageTile(image.Label, MaterialImporter.PreviewImage(path), null); }
                catch (Exception error) when (MaterialImporter.IsFileError(error))
                {
                    return new ImageTile(image.Label, null, File.Exists(path) ? "图片无法预览" : "找不到图片");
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
            ImportButton.IsEnabled = !IsBusy && hasSource && !string.IsNullOrWhiteSpace(DestinationPath.Text);
        }

        private void SetImportBusy(bool busy)
        {
            importing = busy;
            InputPanel.IsEnabled = !IsBusy;
            UpdateBusyFeedback();
            UpdateImportButton();
        }

        private async void ImportFiles(object sender, RoutedEventArgs args)
        {
            if (IsBusy) return;
            var request = new ImportRequest(CurrentMode, CsvPath.Text, ImageRootPath.Text, selectedImages, DestinationPath.Text);
            SetImportBusy(true);
            Issues.Visibility = Visibility.Collapsed;
            OpenResult.IsEnabled = false;
            savedFolder = null;
            SetStatus("正在检查并复制所选文件…");
            Exception permissionError = null;
            try
            {
                var outcome = await Task.Run(() => MaterialImporter.Import(request));
                if (outcome.Issues.Count > 0)
                {
                    ShowIssues(outcome.Issues);
                    SetStatus($"导入未完成，发现 {outcome.Issues.Count} 个问题。", true);
                    string permissionIssue = outcome.Issues.FirstOrDefault(i =>
                        !string.IsNullOrEmpty(i) &&
                        (i.Contains("访问被拒绝") || i.IndexOf("denied", StringComparison.OrdinalIgnoreCase) >= 0));
                    if (permissionIssue != null)
                        permissionError = new UnauthorizedAccessException(permissionIssue);
                }
                else
                {
                    savedFolder = outcome.DirectoryPath;
                    OpenResult.IsEnabled = true;
                    TryRememberDestination();
                    bool datasetListFailed = false;
                    string datasetListError = null;
                    if (request.Mode == ImportMode.Dataset)
                        datasetListFailed = !TryReloadPublishedDatasets(
                            GetImportedDatasetId(outcome.DirectoryPath), out _, out datasetListError);
                    string details = request.Mode == ImportMode.Dataset ? $"{outcome.TrialCount} 条试次，{outcome.ImageCount} 张图片" :
                        request.Mode == ImportMode.Csv ? $"1 份表格，{outcome.TrialCount} 行" : $"{outcome.ImageCount} 张图片";
                    if (datasetListFailed)
                        SetStatus($"导入成功，但材料包列表刷新失败：{datasetListError}", true);
                    else
                        SetStatus($"已导入 {details}。可打开保存位置查看。", success: true);
                }
            }
            catch (Exception ex)
            {
                permissionError = ex;
                ShowIssues(new[] { ex.Message });
                SetStatus($"导入失败：{ex.Message}", true);
            }
            finally
            {
                SetImportBusy(false);
            }
            PromptForPermissionIfNeeded("导入材料文件", permissionError);
        }

        private void ShowIssues(IEnumerable<string> issues)
        {
            Issues.ItemsSource = issues;
            Issues.Visibility = Visibility.Visible;
        }

        private void TryRememberDestination()
        {
            try { LocalInstallation.RememberLibrary(DestinationPath.Text); }
            catch (Exception error) when (MaterialImporter.IsFileError(error)) { }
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
                SetStatus("已安装。下次可从 Windows 开始菜单打开「ABias 实验材料」。", success: true);
                Status.ToolTip = installed;
            }
            catch (Exception error) when (MaterialImporter.IsFileError(error))
            {
                ShowIssues(new[] { error.Message });
                SetStatus("安装未完成。当前程序仍可直接使用。", true);
            }
        }

        private static string FindControlListRoot(string csvPath)
        {
            try
            {
                string directory = Path.GetDirectoryName(Path.GetFullPath(csvPath));
                while (!string.IsNullOrEmpty(directory))
                {
                    string name = Path.GetFileName(directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    if (string.Equals(name, "ControlList", StringComparison.OrdinalIgnoreCase))
                        return directory;
                    directory = Path.GetDirectoryName(directory);
                }
            }
            catch (Exception ex) when (MaterialImporter.IsFileError(ex))
            {
            }
            return null;
        }

        private static string InferImageRoot(string tablePath, string existingRoot,
            bool existingRootAutoInferred, string firstImage)
        {
            var candidates = new List<string>();
            var folders = new List<string>();
            var directory = new FileInfo(tablePath).Directory;
            for (int level = 0; level <= 3 && directory != null; level++, directory = directory.Parent)
                folders.Add(directory.FullName);
            foreach (var folder in folders)
            {
                candidates.Add(folder);
                candidates.Add(Path.Combine(folder, "some_list"));
                candidates.Add(Path.Combine(folder, "ControlList"));
            }
            candidates.Add(FindControlListRoot(tablePath));
            foreach (var folder in folders)
                candidates.Add(Path.Combine(folder, "Assets", "StreamingAssets", "TestImg"));
            if (!string.IsNullOrWhiteSpace(existingRoot) && !existingRootAutoInferred)
                candidates.Add(existingRoot);

            return candidates.Where(root => !string.IsNullOrWhiteSpace(root))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(root => MaterialImporter.TryResolveImageFile(root, firstImage, out _, out _));
        }

        private static string GetImportedDatasetId(string directoryPath)
        {
            if (string.IsNullOrWhiteSpace(directoryPath)) return null;
            try
            {
                string trimmed = directoryPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string parent = Path.GetDirectoryName(trimmed);
                return string.IsNullOrEmpty(parent) ? null : Path.GetFileName(parent);
            }
            catch (Exception ex) when (MaterialImporter.IsFileError(ex))
            {
                return null;
            }
        }

        private bool TryReloadPublishedDatasets(string preferredDatasetId, out int count, out string errorMessage)
        {
            count = 0;
            errorMessage = null;
            string previousId = null;
            int previousVersion = 0;
            if (PublishedDatasetsCombo.SelectedItem is LocalDatasetEntry previous)
            {
                previousId = previous.DatasetId;
                previousVersion = previous.Version;
            }

            List<LocalDatasetEntry> list;
            try
            {
                list = PicoAdbSync.ListPublishedDatasets(DestinationPath.Text?.Trim() ?? "");
            }
            catch (Exception ex) when (MaterialImporter.IsFileError(ex))
            {
                errorMessage = ex.Message;
                return false;
            }

            PublishedDatasetsCombo.ItemsSource = null;
            PublishedDatasetsCombo.ItemsSource = list;
            count = list.Count;
            if (list.Count == 0)
                return true;

            LocalDatasetEntry target = null;
            if (!string.IsNullOrWhiteSpace(preferredDatasetId))
            {
                target = list.FirstOrDefault(item =>
                    string.Equals(item.DatasetId, preferredDatasetId, StringComparison.OrdinalIgnoreCase));
            }
            if (target == null && !string.IsNullOrEmpty(previousId))
            {
                target = list.FirstOrDefault(item =>
                    string.Equals(item.DatasetId, previousId, StringComparison.OrdinalIgnoreCase) &&
                    item.Version == previousVersion);
            }
            PublishedDatasetsCombo.SelectedItem = target ?? list[0];
            return true;
        }

        private void RefreshPublishedDatasetsClick(object sender, RoutedEventArgs args)
        {
            if (IsBusy) return;
            if (!TryReloadPublishedDatasets(null, out int count, out string errorMessage))
            {
                SetStatus($"读取已发布材料包列表失败：{errorMessage}", true);
                return;
            }
            SetStatus(count == 0
                ? "当前「保存到」目录下暂无已发布的点探测材料包。"
                : $"已刷新点探测材料包列表，共 {count} 套。");
        }

        private bool TryBuildActivePlan(out LocalDatasetEntry dataset, out DotProbeActivePlan plan)
        {
            plan = null;
            dataset = PublishedDatasetsCombo.SelectedItem as LocalDatasetEntry;
            if (dataset == null)
            {
                SetStatus("请先在下拉框中选择已发布的点探测材料包。", true);
                return false;
            }
            if (dataset.ExperimentType != "dotProbe")
            {
                SetStatus("点探测运行计划只能使用点探测材料包。", true);
                return false;
            }
            if (!int.TryParse(LoopCountBox.Text.Trim(), out int loopCount) || loopCount < 1 || loopCount > 100)
            {
                SetStatus("循环次数须填写 1 到 100 之间的整数。", true);
                return false;
            }
            if (!int.TryParse(RandomSeedBox.Text.Trim(), out int seed) || seed < 0)
            {
                SetStatus("随机种子须填写 0 或正整数（0 表示每次自动随机）。", true);
                return false;
            }
            plan = new DotProbeActivePlan
            {
                DatasetId = dataset.DatasetId,
                Version = dataset.Version,
                OrderMode = OrderModeCombo.SelectedIndex == 1 ? "sequential" : "random",
                LoopEnabled = LoopEnabledCheck.IsChecked == true,
                LoopCount = loopCount,
                AvoidAdjacentRepeat = AvoidAdjacentRepeatCheck.IsChecked == true,
                Seed = seed,
                UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
            };
            return true;
        }

        private static string DescribeActivePlan(DotProbeActivePlan plan)
        {
            string mode = plan.OrderMode == "sequential" ? "顺序读取" : "随机读取";
            string loop = plan.LoopEnabled ? $"循环 {plan.LoopCount} 次" : "不循环";
            string adjacent = plan.AvoidAdjacentRepeat ? "防跨轮连号" : "不防跨轮连号";
            return $"{mode}，{loop}，{adjacent}，随机种子 {plan.Seed}";
        }

        private void WriteLocalActivePlan(object sender, RoutedEventArgs args)
        {
            if (IsBusy) return;
            if (!TryBuildActivePlan(out var dataset, out var plan)) return;
            Exception permissionError = null;
            try
            {
                string root = DestinationPath.Text.Trim();
                PicoAdbSync.WriteActivePlanFile(root, dataset, plan);
                string target = Path.Combine(root, "active_plan.json");
                SetStatus($"已写入本地配置：{target}（材料包 {dataset.DatasetId} v{dataset.Version}，{DescribeActivePlan(plan)}）。", success: true);
            }
            catch (Exception ex)
            {
                permissionError = ex;
                SetStatus($"写入本地配置失败：{ex.Message}", true);
            }
            PromptForPermissionIfNeeded("写入本地运行配置", permissionError);
        }

        private async void PushDatasetToPico(object sender, RoutedEventArgs args)
        {
            if (IsBusy) return;
            if (!TryBuildActivePlan(out var dataset, out var plan)) return;
            string adbPath = PicoAdbSync.LocateAdb(LocalInstallation.GetCustomAdbPath());
            if (adbPath == null)
            {
                SetStatus("未找到 adb.exe。请将 adb 放到程序同目录的 adb 文件夹，或先指定 ADB 路径。", true);
                return;
            }
            string localRoot = DestinationPath.Text.Trim();
            if (string.IsNullOrWhiteSpace(localRoot))
            {
                SetStatus("请先选择「保存到」目录。", true);
                return;
            }

            SetPushBusy(true);
            SetStatus($"正在通过 USB 推送材料包 {dataset.DatasetId} v{dataset.Version} 到 PICO…");
            Exception permissionError = null;
            try
            {
                string serial = await Task.Run(() =>
                {
                    var devices = PicoAdbSync.ListDevices(adbPath);
                    var readyDevices = devices.Where(d => d.IsReady).ToList();
                    if (readyDevices.Count > 1)
                        throw new IOException("检测到多台 Android 设备，请仅保留目标 PICO 头显连接后再推送");
                    if (readyDevices.Count == 0)
                        throw new IOException(devices.Count == 0
                            ? "未检测到 PICO 头显。请用 USB 数据线连接头显并开启 USB 调试后重试。"
                            : "检测到设备但尚未授权 USB 调试。请在头显弹窗中允许调试后重试。");
                    var device = readyDevices.Single();
                    if (!PicoAdbSync.IsPackageInstalled(adbPath, device.Serial, "com.abias.picogame"))
                        throw new IOException("目标设备未安装 ABias 应用（com.abias.picogame），请先在目标 PICO 头显安装应用后再推送。");
                    PicoAdbSync.PushDatasetAndPlan(adbPath, device.Serial, dataset, plan);
                    PicoAdbSync.WriteActivePlanFile(localRoot, dataset, plan);
                    return device.Serial;
                });
                SetStatus($"推送成功：材料包 {dataset.DatasetId} v{dataset.Version} 与 active_plan.json 已写入 PICO（{serial}），本地配置已同步。", success: true);
            }
            catch (Exception ex)
            {
                permissionError = ex;
                SetStatus($"推送材料包失败：{ex.Message}", true);
            }
            finally
            {
                SetPushBusy(false);
                UpdateImportButton();
            }
            PromptForPermissionIfNeeded("推送材料包到 PICO", permissionError);
        }

        private void SetPushBusy(bool busy)
        {
            pushBusy = busy;
            InputPanel.IsEnabled = !IsBusy;
            UpdateBusyFeedback();
            UpdateImportButton();
        }

        #endregion

        #region Experiment parameters

        private void LoadExperimentConfig()
        {
            foreach (string path in PicoAdbSync.ExperimentConfigPaths(DestinationPath.Text.Trim()))
            {
                if (ExperimentRuntimeConfig.TryLoad(path, out var config))
                {
                    DisplayExperimentConfig(config);
                    return;
                }
            }
            DisplayExperimentConfig(ExperimentRuntimeConfig.CreateDefaults());
        }

        private void DisplayExperimentConfig(ExperimentRuntimeConfig config)
        {
            ParamsEnabledCheck.IsChecked = config.Enabled;
            FixationPointTime.Text = config.FixationPointTimeMs.ToString();
            Interval1Min.Text = config.Interval1MinMs.ToString();
            Interval1Max.Text = config.Interval1MaxMs.ToString();
            CueTime.Text = config.CueTimeMs.ToString();
            Interval2Min.Text = config.Interval2MinMs.ToString();
            Interval2Max.Text = config.Interval2MaxMs.ToString();
            TargetTime.Text = config.TargetTimeMs.ToString();
            FeedbackTime.Text = config.FeedbackTimeMs.ToString();
            ReactionTimeMsMin.Text = config.ReactionTimeMinMs.ToString();
            ReactionTimeMsMax.Text = config.ReactionTimeMaxMs.ToString();
            Series.Text = config.Series;
            ExportSessionCheck.IsChecked = config.ExportSession;
            Module.SelectedValue = config.Module;
            Phase.SelectedValue = config.Phase;
            UpdateTimeline(config);
        }

        private static int ReadMilliseconds(TextBox box)
        {
            return int.TryParse(box.Text.Trim(), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out int value) ? value : -1;
        }

        private ExperimentRuntimeConfig ReadExperimentConfig()
        {
            return new ExperimentRuntimeConfig
            {
                Enabled = ParamsEnabledCheck.IsChecked == true,
                FixationPointTimeMs = ReadMilliseconds(FixationPointTime),
                Interval1MinMs = ReadMilliseconds(Interval1Min),
                Interval1MaxMs = ReadMilliseconds(Interval1Max),
                CueTimeMs = ReadMilliseconds(CueTime),
                Interval2MinMs = ReadMilliseconds(Interval2Min),
                Interval2MaxMs = ReadMilliseconds(Interval2Max),
                TargetTimeMs = ReadMilliseconds(TargetTime),
                FeedbackTimeMs = ReadMilliseconds(FeedbackTime),
                ReactionTimeMinMs = ReadMilliseconds(ReactionTimeMsMin),
                ReactionTimeMaxMs = ReadMilliseconds(ReactionTimeMsMax),
                Series = Series.Text,
                ExportSession = ExportSessionCheck.IsChecked == true,
                Module = Module.SelectedValue as string,
                Phase = Phase.SelectedValue as string
            };
        }

        private void RefreshTimeline(object sender, TextChangedEventArgs args)
        {
            UpdateTimeline(ReadExperimentConfig());
        }

        private void UpdateTimeline(ExperimentRuntimeConfig config)
        {
            string Duration(int ms) => ms >= 0 && ms <= 60000 ? $"{ms}ms" : "—";
            string Range(int min, int max) => min >= 0 && min <= max && max <= 30000 ? $"{min}~{max}ms" : "—";
            Timeline1.Text = Duration(config.FixationPointTimeMs);
            Timeline2.Text = Range(config.Interval1MinMs, config.Interval1MaxMs);
            Timeline3.Text = Duration(config.CueTimeMs);
            Timeline4.Text = Range(config.Interval2MinMs, config.Interval2MaxMs);
            Timeline5.Text = Duration(config.TargetTimeMs);
            Timeline6.Text = Duration(config.FeedbackTimeMs);
            TimelineSummary.Text = config.FormatTimelineSummary();
            TimingHint.Text = config.ValidateTiming(out string error)
                ? "作答时限可填 50～60000 ms，其余计时项可填 0～30000 ms。"
                : error;
        }

        private void ResetExperimentConfig(object sender, RoutedEventArgs args)
        {
            if (IsBusy) return;
            DisplayExperimentConfig(ExperimentRuntimeConfig.CreateDefaults());
            SetStatus("已恢复默认参数。保存或推送后生效。");
        }

        private async void SaveExperimentConfig(object sender, RoutedEventArgs args)
        {
            await ApplyExperimentConfigAsync(false);
        }

        private async void PushExperimentConfig(object sender, RoutedEventArgs args)
        {
            await ApplyExperimentConfigAsync(true);
        }

        private async Task ApplyExperimentConfigAsync(bool push)
        {
            if (IsBusy) return;
            var config = ReadExperimentConfig();
            if (!config.Validate(out string error))
            {
                SetStatus(error, true);
                return;
            }
            Series.Text = config.Series;
            var device = ParamsDeviceCombo.SelectedItem as PicoDeviceInfo;
            if (push && device?.IsReady != true)
            {
                SetStatus("请选择已授权的 PICO 设备，连接后点击刷新。", true);
                return;
            }

            string library = DestinationPath.Text.Trim();
            string operation = "保存本地实验参数";
            Exception permissionError = null;
            SetPushBusy(true);
            SetStatus("正在保存本地实验参数…");
            try
            {
                await Task.Run(() => PicoAdbSync.WriteLocalExperimentConfig(library, config));
                if (push)
                {
                    operation = "推送实验参数到 PICO";
                    SetStatus($"已保存本地参数，正在推送到 {device.Serial}…");
                    await Task.Run(() => PicoAdbSync.PushExperimentConfig(
                        PicoAdbSync.LocateAdb(LocalInstallation.GetCustomAdbPath()), device.Serial, config));
                    SetStatus($"已保存并推送到 {device.Serial}。请重开头显实验。", success: true);
                }
                else
                {
                    SetStatus("实验参数已保存到本地。" + config.FormatTimelineSummary(), success: true);
                }
            }
            catch (Exception ex)
            {
                permissionError = ex;
                SetStatus($"{operation}失败：{ex.Message}", true);
            }
            finally
            {
                SetPushBusy(false);
            }
            PromptForPermissionIfNeeded(operation, permissionError);
        }

        #endregion

        #region PICO Data Export Workspace

        private async void ToggleExportWorkspace(object sender, RoutedEventArgs args)
        {
            bool showExport = sender == ExportModeButton;
            bool showParams = sender == ParamsNavButton;
            if (IsBusy || (showExport == inExportMode && showParams == inParamsMode)) return;
            inExportMode = showExport;
            inParamsMode = showParams;

            void ShowPage(Button nav, Grid workspace, FrameworkElement footer, bool active)
            {
                workspace.Visibility = footer.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
                nav.SetResourceReference(StyleProperty, active ? "NavPillButtonActive" : "NavPillButton");
            }
            ShowPage(ImportNavButton, ImportWorkspaceGrid, ImportFooterButtons, !showExport && !showParams);
            ShowPage(ParamsNavButton, ParamsWorkspaceGrid, ParamsFooterButtons, showParams);
            ShowPage(ExportModeButton, ExportWorkspaceGrid, ExportFooterButtons, showExport);
            HeaderTitle.Text = showParams ? "点探测实验参数" : showExport ? "PICO 实验数据导出" : "ABias 实验材料";
            HeaderSubtitle.Text = showParams ? "调整试次计时、有效反应时与场次标签" : showExport
                ? "接收实验数据，对齐被试并导出 Excel"
                : "导入试次表与刺激图片，配置 PICO 出题计划";

            if (showParams)
            {
                SetStatus("可保存到本地或通过 USB 推送到所选头显。");
                await RefreshUsbDevicesAsync();
                return;
            }

            if (inExportMode)
            {
                if (!exportWorkspaceLoaded || exportMetadataLoadFailed) LoadExportWorkspaceFromDisk();
                await RefreshUsbDevicesAsync();
            }
            else
            {
                SetStatus("已切回材料导入模式。");
            }
        }

        private string RawCsvDir => Path.Combine(ExportDirBox.Text.Trim(), "RawCSV");
        private string ExcelOutputDir => Path.Combine(ExportDirBox.Text.Trim(), "ExcelOutputs");

        private void ChooseExportWorkspace(object sender, RoutedEventArgs args)
        {
            if (IsBusy) return;
            string selected = ChooseFolder("选择 PICO 实验数据的保存仓库目录。", ExportDirBox.Text);
            if (selected == null) return;
            if (!PersistExportMetadata(out string persistError))
            {
                SetStatus($"保存当前仓库元数据失败，已取消切换仓库：{persistError}", true);
                return;
            }
            try
            {
                if (wirelessServer.IsRunning)
                    wirelessServer.UpdateDirectory(Path.Combine(selected, "RawCSV"));
            }
            catch (Exception ex)
            {
                SetStatus($"切换无线保存目录失败：{ex.Message}", true);
                return;
            }
            ExportDirBox.Text = selected;
            lastExportOutputDir = null;
            try { LocalInstallation.RememberExportWorkspace(selected); } catch { }
            LoadExportWorkspaceFromDisk();
        }

        private void LoadExportWorkspaceFromDisk()
        {
            exportWorkspaceLoaded = false;
            exportMetadataLoadFailed = false;
            loadedWorkspaceRoot = null;
            try
            {
                LoadWorkspaceContents();
            }
            catch (Exception ex)
            {
                exportMetadataLoadFailed = true;
                SetStatus($"仓库加载失败，已暂停保存元数据：{ex.Message}", true);
            }
        }

        private void LoadWorkspaceContents()
        {
            string root = ExportDirBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(root)) return;

            RefreshWirelessAddresses();
            exportMetadata = SubjectRosterService.LoadMetadata(root, out exportMetadataLoadFailed);
            roster.Clear();
            foreach (var r in exportMetadata.Roster)
                roster.Add(r);
            if (roster.Count > 0) RosterCombo.SelectedIndex = 0;

            foreach (var session in sessions) session.PropertyChanged -= SessionPropertyChanged;
            sessions.Clear();
            var filter = activeFilter;
            int rejected = 0;
            var metaByFile = exportMetadata.Sessions
                .Where(m => !string.IsNullOrWhiteSpace(m.FileName))
                .GroupBy(m => m.FileName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);

            var searchDirs = new List<string>();
            if (Directory.Exists(RawCsvDir)) searchDirs.Add(RawCsvDir);
            if (Directory.Exists(root)) searchDirs.Add(root);

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string dir in searchDirs)
            {
                foreach (string csv in Directory.GetFiles(dir, "*.csv", SearchOption.TopDirectoryOnly).OrderByDescending(File.GetLastWriteTime))
                {
                    string name = Path.GetFileName(csv);
                    if (!seen.Add(name)) continue;
                    if (TryAddOrRefreshSession(csv, metaByFile.TryGetValue(name, out var m) ? m.SourceChannel : "本地", "已加载", filter, m) == null)
                        rejected++;
                }
            }

            loadedWorkspaceRoot = root;
            exportWorkspaceLoaded = true;
            UpdateExportSummary();
            if (exportMetadataLoadFailed)
            {
                MessageBox.Show(this, "无法读取仓库元数据，已暂停保存名单和场次绑定。请检查文件内容或占用情况后重新加载仓库。",
                    "元数据读取失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (rejected > 0)
            {
                SetStatus($"已加载 {sessions.Count} 场，跳过 {rejected} 份无效或无法读取的 CSV。", true);
                return;
            }
            SetStatus(sessions.Count == 0
                ? "当前数据仓库暂无实验记录。可通过 USB 拉取、开启无线接收或导入本地文件夹。"
                : $"已加载 {sessions.Count} 场实验记录。可对齐被试信息后导出 Excel。");
        }

        private TrialSessionItem TryAddOrRefreshSession(string csvPath, string sourceChannel, string syncBadge,
            TrialFilterSettings filter, SessionMetadataEntry existingMeta = null)
        {
            try
            {
                var parsed = TrialCsvReader.ReadFile(csvPath);
                var existing = sessions.FirstOrDefault(s => string.Equals(s.FileName, parsed.FileName, StringComparison.OrdinalIgnoreCase));
                var item = new TrialSessionItem(parsed)
                {
                    SourceChannel = sourceChannel,
                    SyncBadge = syncBadge
                };

                if (existing != null)
                {
                    item.ApplyMetadata(existing.ToMetadata());
                    item.SourceChannel = sourceChannel;
                    item.SyncBadge = syncBadge;
                    item.IsSelected = existing.IsSelected;
                    int idx = sessions.IndexOf(existing);
                    item.Recalculate(filter);
                    existing.PropertyChanged -= SessionPropertyChanged;
                    sessions[idx] = item;
                }
                else
                {
                    if (existingMeta == null && exportWorkspaceLoaded)
                        existingMeta = exportMetadata.Sessions.LastOrDefault(m =>
                            string.Equals(m.FileName, parsed.FileName, StringComparison.OrdinalIgnoreCase));
                    if (existingMeta != null) item.ApplyMetadata(existingMeta);
                    item.Recalculate(filter);
                    sessions.Insert(0, item);
                }
                item.PropertyChanged += SessionPropertyChanged;
                return item;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                ex is InvalidDataException || ex is ArgumentException)
            {
                var stale = sessions.FirstOrDefault(s => string.Equals(s.FullPath, csvPath, StringComparison.OrdinalIgnoreCase));
                if (stale != null)
                {
                    stale.IsSelected = false;
                    stale.SyncBadge = "刷新失败";
                }
                SetStatus($"无法加载 {Path.GetFileName(csvPath)}：{ex.Message}", true);
                return null;
            }
        }

        private void ImportLocalTrialFolder(object sender, RoutedEventArgs args)
        {
            string folder = ChooseFolder("选择包含 PICO 原始试次 CSV 文件的文件夹。", ExportDirBox.Text);
            if (folder == null) return;

            Directory.CreateDirectory(RawCsvDir);
            if (!TryReadFilter(out var filter)) return;
            int added = 0;
            int skipped = 0;
            foreach (string src in Directory.GetFiles(folder, "*.csv", SearchOption.AllDirectories))
            {
                string parentName = Path.GetFileName(Path.GetDirectoryName(src) ?? "");
                if (parentName == "中文表头" || parentName == "中文表头CSV") continue;

                string dest = Path.Combine(RawCsvDir, Path.GetFileName(src));
                try
                {
                    TrialCsvReader.ReadFile(src); // Validate before copying
                    if (!string.Equals(Path.GetFullPath(src), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
                        File.Copy(src, dest, true);
                    if (TryAddOrRefreshSession(dest, "本地", "已导入", filter) != null) added++;
                    else skipped++;
                }
                catch
                {
                    skipped++;
                }
            }

            bool metadataSaved = PersistExportMetadata(out string persistError);
            UpdateExportSummary();
            if (!metadataSaved)
                SetMetadataPersistFailure(persistError);
            else
                SetStatus($"本地文件夹导入完成：成功加载 {added} 份实验 CSV" + (skipped > 0 ? $"（跳过 {skipped} 份非实验表）" : "") + "。");
        }

        private async void RefreshUsbDevices(object sender, RoutedEventArgs args)
        {
            await RefreshUsbDevicesAsync();
        }

        private async Task RefreshUsbDevicesAsync()
        {
            if (IsBusy) return;
            int revision = ++usbRefreshRevision;
            string previousSerial = (ParamsDeviceCombo.SelectedItem as PicoDeviceInfo)?.Serial;
            detectedDevices.Clear();
            UsbDeviceCombo.ItemsSource = null;
            ParamsDeviceCombo.ItemsSource = null;
            PullUsbButton.IsEnabled = PushWirelessCfgButton.IsEnabled = false;
            ParamsDeviceHint.Text = UsbStatusHint.Text = "正在检测 USB 连接的 PICO 头显…";
            try
            {
                string adbPath = PicoAdbSync.LocateAdb(LocalInstallation.GetCustomAdbPath());
                if (adbPath == null)
                {
                    ParamsDeviceHint.Text = UsbStatusHint.Text = "未找到 adb.exe。请将 adb 放入同目录 adb 文件夹，或点击「指定 adb」。";
                    return;
                }

                var devices = await Task.Run(() => PicoAdbSync.ListDevices(adbPath));
                if (revision != usbRefreshRevision) return;
                detectedDevices = devices;
                UsbDeviceCombo.ItemsSource = devices.Select(d => d.DisplayText).ToList();
                if (devices.Count > 0) UsbDeviceCombo.SelectedIndex = 0;
                ParamsDeviceCombo.DisplayMemberPath = nameof(PicoDeviceInfo.DisplayText);
                ParamsDeviceCombo.ItemsSource = devices;
                ParamsDeviceCombo.SelectedItem = devices.FirstOrDefault(d => d.Serial == previousSerial)
                    ?? devices.FirstOrDefault(d => d.IsReady) ?? devices.FirstOrDefault();

                int readyCount = devices.Count(d => d.IsReady);
                PullUsbButton.IsEnabled = PushWirelessCfgButton.IsEnabled = readyCount > 0;
                if (readyCount > 0)
                {
                    ParamsDeviceHint.Text = $"已就绪 {readyCount} 台设备，请核对所选头显。";
                    UsbStatusHint.Text = $"已就绪 {readyCount} 台设备（ADB: {Path.GetFileName(adbPath)}）。点击下方按钮增量拉取。";
                }
                else
                {
                    ParamsDeviceHint.Text = UsbStatusHint.Text = devices.Count == 0
                        ? "未检测到 PICO。请用数据线连接头显并开启 USB 调试。"
                        : "设备未就绪。请戴上头显允许 USB 调试，然后刷新。";
                }
            }
            catch (Exception ex)
            {
                if (revision != usbRefreshRevision) return;
                ParamsDeviceHint.Text = UsbStatusHint.Text = $"检测设备失败：{ex.Message}";
            }
        }

        private async void ChooseCustomAdb(object sender, RoutedEventArgs args)
        {
            var dialog = new OpenFileDialog
            {
                Title = "选择 adb.exe",
                Filter = "ADB 可执行文件 (adb.exe)|adb.exe"
            };
            if (dialog.ShowDialog(this) != true) return;
            try { LocalInstallation.RememberCustomAdbPath(dialog.FileName); }
            catch (Exception ex)
            {
                SetStatus($"保存 ADB 路径失败：{ex.Message}", true);
                return;
            }
            await RefreshUsbDevicesAsync();
        }

        private void SetExportBusy(bool busy)
        {
            exportBusy = busy;
            ExportWorkspaceGrid.IsEnabled = !busy;
            ExportFooterButtons.IsEnabled = !busy;
            UpdateBusyFeedback();
            UpdateImportButton();
        }

        private void UpdateBusyFeedback()
        {
            bool busy = IsBusy;
            BusyProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            ImportNavButton.IsEnabled = !busy;
            ParamsNavButton.IsEnabled = !busy;
            ExportModeButton.IsEnabled = !busy;
            ParamsWorkspaceGrid.IsEnabled = !busy;
            ParamsFooterButtons.IsEnabled = !busy;
        }

        private async void PullFromPicoUsb(object sender, RoutedEventArgs args)
        {
            if (IsBusy) return;
            string adbPath = PicoAdbSync.LocateAdb(LocalInstallation.GetCustomAdbPath());
            if (adbPath == null)
            {
                SetStatus("未找到 adb.exe，请先指定 ADB 路径。", true);
                return;
            }
            var selectedDev = UsbDeviceCombo.SelectedIndex >= 0 && UsbDeviceCombo.SelectedIndex < detectedDevices.Count
                ? detectedDevices[UsbDeviceCombo.SelectedIndex]
                : detectedDevices.FirstOrDefault(d => d.IsReady);
            if (selectedDev == null || !selectedDev.IsReady)
            {
                SetStatus("没有可用的已授权 PICO 设备，请先检查 USB 连接并刷新。", true);
                return;
            }

            SetExportBusy(true);
            PullUsbButton.IsEnabled = false;
            SetStatus($"正在从 {selectedDev.DisplayText} 增量拉取实验数据…");
            Exception permissionError = null;
            try
            {
                string directory = RawCsvDir;
                string serial = selectedDev.Serial;
                var report = await Task.Run(() => PicoAdbSync.PullIncremental(adbPath, serial, directory));
                var filter = activeFilter;
                int rejected = 0;
                foreach (string f in report.AddedFiles)
                    if (TryAddOrRefreshSession(f, "USB", "新增", filter) == null) rejected++;
                foreach (string f in report.UpdatedFiles)
                    if (TryAddOrRefreshSession(f, "USB", "已更新", filter) == null) rejected++;

                bool metadataSaved = PersistExportMetadata(out string persistError);
                UpdateExportSummary();

                if (rejected > 0)
                {
                    string warning = $"USB 已拉取 {report.AddedFiles.Count + report.UpdatedFiles.Count} 份，{rejected} 份无法解析，未纳入本次刷新。";
                    if (!metadataSaved) warning += $" 已在当前窗口应用，但保存到仓库失败：{persistError}";
                    SetStatus(warning, true);
                }
                else if (!string.IsNullOrWhiteSpace(report.ErrorMessage))
                {
                    SetStatus(metadataSaved
                        ? report.ErrorMessage
                        : $"{report.ErrorMessage} 已在当前窗口应用，但保存到仓库失败：{persistError}", true);
                }
                else if (!metadataSaved)
                {
                    SetMetadataPersistFailure(persistError);
                }
                else
                {
                    SetStatus($"USB 拉取完成：新增 {report.AddedFiles.Count} 份、更新 {report.UpdatedFiles.Count} 份、跳过未变更 {report.SkippedUnchanged} 份。", success: true);
                }
            }
            catch (Exception ex)
            {
                permissionError = ex;
                SetStatus($"USB 拉取失败：{ex.Message}", true);
            }
            finally
            {
                SetExportBusy(false);
                PullUsbButton.IsEnabled = true;
            }
            PromptForPermissionIfNeeded("从 PICO 拉取数据", permissionError);
        }

        private string RefreshWirelessAddresses()
        {
            var previous = WirelessIpCombo.SelectedItem as LanAddressOption;
            string previousAddress = previous?.Address;
            var options = WirelessReceiverServer.GetLocalLanAddressOptions()
                .Where(o => !string.Equals(o.Address, "127.0.0.1", StringComparison.Ordinal))
                .ToList();
            WirelessIpCombo.ItemsSource = options;

            LanAddressOption selected = null;
            if (!string.IsNullOrEmpty(previousAddress))
            {
                selected = options.FirstOrDefault(o =>
                    string.Equals(o.Address, previousAddress, StringComparison.OrdinalIgnoreCase));
            }
            if (selected == null)
                selected = options.FirstOrDefault(o => o.IsRecommended) ?? options.FirstOrDefault();
            WirelessIpCombo.SelectedItem = selected;
            return selected?.Address;
        }

        private static string FormatWirelessEndpointDisplay(string url, LanAddressOption option)
        {
            if (option == null || string.IsNullOrWhiteSpace(option.InterfaceName)) return url;
            return $"{url}（{option.InterfaceName}）";
        }

        private void RefreshWirelessIpClick(object sender, RoutedEventArgs args)
        {
            string ip = RefreshWirelessAddresses();
            var option = WirelessIpCombo.SelectedItem as LanAddressOption;
            if (option == null || string.IsNullOrEmpty(ip))
            {
                if (wirelessServer.IsRunning) WirelessEndpointBox.Text = "未检测到局域网 IPv4 地址";
                SetStatus("未检测到可供头显访问的局域网 IPv4 地址。", true);
                return;
            }
            if (wirelessServer.IsRunning)
            {
                WirelessEndpointBox.Text = FormatWirelessEndpointDisplay(
                    $"http://{ip}:{wirelessServer.ListeningPort}", option);
            }
            SetStatus($"已刷新局域网 IP 列表，当前选中：{option.DisplayLabel}");
        }

        private async void PushWirelessConfigToPico(object sender, RoutedEventArgs args)
        {
            string adbPath = PicoAdbSync.LocateAdb(LocalInstallation.GetCustomAdbPath());
            var selectedDev = UsbDeviceCombo.SelectedIndex >= 0 && UsbDeviceCombo.SelectedIndex < detectedDevices.Count
                ? detectedDevices[UsbDeviceCombo.SelectedIndex]
                : detectedDevices.FirstOrDefault(d => d.IsReady);
            if (adbPath == null || selectedDev == null || !selectedDev.IsReady)
            {
                SetStatus("请先通过 USB 连接并授权 PICO，再写入无线配置。", true);
                return;
            }

            if (IsBusy) return;
            string previousIp = (WirelessIpCombo.SelectedItem as LanAddressOption)?.Address;
            string ip = RefreshWirelessAddresses();
            if (ip == null)
            {
                SetStatus("未检测到可供头显访问的局域网 IPv4 地址。", true);
                return;
            }
            int port = wirelessServer.IsRunning ? wirelessServer.ListeningPort : WirelessReceiverServer.DefaultHttpPort;
            string url = $"http://{ip}:{port}";
            if (previousIp != ip)
            {
                SetStatus("局域网地址已变化，请确认下方选中的 IP 后再次写入。", true);
                return;
            }
            string code = RequirePairCodeCheck.IsChecked == true ? PairCodeBox.Text.Trim() : "";

            Exception permissionError = null;
            try
            {
                wirelessServer.ConfigurePairing(RequirePairCodeCheck.IsChecked == true, code);
                string serial = selectedDev.Serial;
                var selectedOption = WirelessIpCombo.SelectedItem as LanAddressOption;
                string displayUrl = FormatWirelessEndpointDisplay(url, selectedOption);
                WirelessEndpointBox.Text = $"正在写入  {displayUrl}";
                SetStatus("正在通过 USB 写入无线接收配置…");
                SetExportBusy(true);
                await Task.Run(() => PicoAdbSync.PushWirelessConfig(adbPath, serial, url, code));
                WirelessEndpointBox.Text = $"已写入  {displayUrl}";
                SetStatus($"已将无线接收配置写入 PICO（{url}）。拔下数据线后，同局域网即可自动推送数据。", success: true);
            }
            catch (Exception ex)
            {
                permissionError = ex;
                var selectedOption = WirelessIpCombo.SelectedItem as LanAddressOption;
                WirelessEndpointBox.Text = $"写入失败  {FormatWirelessEndpointDisplay(url, selectedOption)}";
                SetStatus($"写入无线配置失败：{ex.Message}", true);
            }
            finally { SetExportBusy(false); }
            PromptForPermissionIfNeeded("写入无线配置到 PICO", permissionError);
        }

        private void UpdateReceiverButton()
        {
            bool running = wirelessServer.IsRunning;
            WirelessToggleButton.Content = running ? "停止无线接收" : "开启无线接收";
            WirelessToggleButton.Tag = running ? "Running" : null;
        }

        private void ToggleWirelessReceiver(object sender, RoutedEventArgs args)
        {
            if (wirelessServer.IsRunning)
            {
                wirelessServer.Stop();
                UpdateReceiverButton();
                WirelessEndpointBox.Text = "未开启无线接收";
                WirelessStatusHint.Text = "无线接收已停止。";
                SetStatus("局域网无线接收已关闭。");
                return;
            }

            string code = PairCodeBox.Text.Trim();
            bool requireCode = RequirePairCodeCheck.IsChecked == true;
            if (requireCode && string.IsNullOrWhiteSpace(code))
            {
                SetStatus("启用配对码校验时必须填写配对码。", true);
                return;
            }

            try
            {
                Directory.CreateDirectory(RawCsvDir);
                wirelessServer.Start(RawCsvDir, requireCode, code);
                UpdateReceiverButton();
                string ip = RefreshWirelessAddresses();
                var option = WirelessIpCombo.SelectedItem as LanAddressOption;
                WirelessEndpointBox.Text = ip == null ? "未检测到局域网 IPv4 地址"
                    : FormatWirelessEndpointDisplay($"http://{ip}:{wirelessServer.ListeningPort}", option);
                WirelessStatusHint.Text = requireCode
                    ? $"已开启接收（配对码：{code}）。头显同 Wi-Fi 下自动发现或按配置推送。"
                    : "已开启局域网免密直连。请注意避免多人实验串台。";
                SetStatus($"局域网无线接收已开启，监听端口 {wirelessServer.ListeningPort}。", success: true);
            }
            catch (Exception ex)
            {
                SetStatus($"无法启动无线接收：{ex.Message}", true);
            }
        }

        private void WirelessOptionChanged(object sender, RoutedEventArgs args)
        {
            if (!ready) return;
            bool required = RequirePairCodeCheck.IsChecked == true;
            try
            {
                wirelessServer.ConfigurePairing(required, PairCodeBox.Text);
                if (wirelessServer.IsRunning)
                    WirelessStatusHint.Text = required ? "已启用配对码校验。" : "已开启局域网免密直连。";
            }
            catch (ArgumentException ex)
            {
                // Stop immediately so clearing a code cannot enable anonymous uploads.
                if (wirelessServer.IsRunning)
                {
                    wirelessServer.Stop();
                    UpdateReceiverButton();
                    WirelessEndpointBox.Text = "未开启无线接收";
                }
                WirelessStatusHint.Text = ex.Message;
            }
        }

        private void RegeneratePairCode(object sender, RoutedEventArgs args)
        {
            PairCodeBox.Text = WirelessReceiverServer.GenerateRandomPairCode();
        }

        private void OnWirelessFileReceived(object sender, WirelessReceivedEventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!exportWorkspaceLoaded || !string.Equals(Path.GetDirectoryName(e.FullPath),
                    Path.GetFullPath(RawCsvDir), StringComparison.OrdinalIgnoreCase)) return;
                if (TryAddOrRefreshSession(e.FullPath, "无线", e.WasUpdated ? "无线更新" : "无线新增", activeFilter) == null)
                {
                    SetStatus($"无线文件 {e.FileName} 无法读取或 CSV 格式无效。", true);
                    return;
                }
                bool metadataSaved = PersistExportMetadata(out string persistError);
                UpdateExportSummary();
                if (!metadataSaved)
                    SetMetadataPersistFailure(persistError);
                else
                    SetStatus($"无线收到 {e.FileName}（来自 {e.DeviceId}），列表已自动刷新。", success: true);
            }));
        }

        private void OnWirelessLogMessage(object sender, string msg)
        {
            Dispatcher.BeginInvoke(new Action(() => WirelessStatusHint.Text = msg));
        }

        private bool TryReadFilter(out TrialFilterSettings filter)
        {
            filter = null;
            double? minRt = TrialCsvReader.ParseDouble(MinRtBox.Text);
            double? maxRt = TrialCsvReader.ParseDouble(MaxRtBox.Text);
            if (!minRt.HasValue || !maxRt.HasValue)
            {
                SetStatus("RT 下限和上限必须填写有限的非负数（毫秒）。", true);
                return false;
            }
            try { TrialCsvReader.ValidateThresholds(minRt.Value, maxRt.Value); }
            catch (ArgumentException ex)
            {
                SetStatus(ex.Message, true);
                return false;
            }
            filter = new TrialFilterSettings
            {
                UseRecordThresholds = UseRecordThresholdCheck.IsChecked == true,
                CustomMinRtMs = minRt.Value,
                CustomMaxRtMs = maxRt.Value,
                ExcludeTimeout = ExcludeTimeoutCheck.IsChecked == true,
                EnforceTargetLimit = EnforceTargetLimitCheck.IsChecked == true
            };
            return true;
        }

        private void FilterOptionChanged(object sender, RoutedEventArgs args)
        {
            if (!ready || !inExportMode || IsBusy) return;
            ReapplyFilterToAllSessions();
        }

        private void FilterTextLostFocus(object sender, RoutedEventArgs args)
        {
            if (!ready || !inExportMode || IsBusy) return;
            ReapplyFilterToAllSessions();
        }

        private void ApplyFilterButtonClick(object sender, RoutedEventArgs args)
        {
            if (ReapplyFilterToAllSessions())
                SetStatus($"已按当前 RT 规则重算全部 {sessions.Count} 场统计：{activeFilter.DescribeRule()}。", success: true);
        }

        private bool ReapplyFilterToAllSessions()
        {
            if (!TryReadFilter(out var filter)) return false;
            activeFilter = filter;
            foreach (var s in sessions)
                s.Recalculate(filter);
            RefreshTrialDetailPreview();
            UpdateExportSummary();
            return true;
        }

        private void ImportSubjectRoster(object sender, RoutedEventArgs args)
        {
            var dialog = new OpenFileDialog
            {
                Title = "导入被试名单 CSV（含 UID / 学号 / 电话号码 / 组别）",
                Filter = "CSV 表格 (*.csv)|*.csv"
            };
            if (dialog.ShowDialog(this) != true) return;

            try
            {
                var imported = SubjectRosterService.ImportRosterCsv(dialog.FileName);
                roster.Clear();
                foreach (var r in imported)
                    roster.Add(r);
                if (roster.Count > 0) RosterCombo.SelectedIndex = 0;
                if (!PersistExportMetadata(out string persistError))
                    SetMetadataPersistFailure(persistError);
                else
                    SetStatus($"已导入 {roster.Count} 位被试名单，可在上方下拉绑定或点「按顺序批量对齐」。", success: true);
            }
            catch (Exception ex)
            {
                SetStatus($"导入被试名单失败：{ex.Message}", true);
            }
        }

        private void BindSelectedSubjectToSession(object sender, RoutedEventArgs args)
        {
            if (!(RosterCombo.SelectedItem is SubjectRecord subject))
            {
                SetStatus("请先导入并在下拉框中选择一位被试。", true);
                return;
            }
            if (!(SessionsGrid.SelectedItem is TrialSessionItem session))
            {
                SetStatus("请先在下方列表单击选中一场实验记录。", true);
                return;
            }
            session.ApplySubject(subject);
            bool metadataSaved = PersistExportMetadata(out string persistError);
            RefreshTrialDetailPreview();
            if (!metadataSaved)
                SetMetadataPersistFailure(persistError);
            else
                SetStatus($"已将「{subject.DisplayLabel}」绑定到 {session.FileName}。", success: true);
        }

        private void AutoAlignSubjectsByOrder(object sender, RoutedEventArgs args)
        {
            if (roster.Count == 0)
            {
                SetStatus("请先点击「导入被试名单 CSV…」导入被试信息。", true);
                return;
            }
            var targets = sessions.Where(s => s.IsSelected).OrderBy(s => s.RecordedTime, StringComparer.Ordinal).ToList();
            if (targets.Count == 0)
            {
                SetStatus("请先勾选要对齐的实验场次。", true);
                return;
            }

            int count = Math.Min(roster.Count, targets.Count);
            int bound = targets.Take(count).Count(t => t.HasSubjectBinding);
            bool overwrite = false;
            if (bound > 0)
            {
                var answer = MessageBox.Show(this,
                    $"按记录时间与名单逐行对齐，前 {count} 场中已有 {bound} 场绑定。\n" +
                    "选择“是”覆盖已有绑定，“否”保留绑定并跳过对应名单行，“取消”退出。",
                    "确认批量对齐", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.No);
                if (answer == MessageBoxResult.Cancel) return;
                overwrite = answer == MessageBoxResult.Yes;
            }
            int aligned = 0;
            for (int i = 0; i < count; i++)
            {
                if (!overwrite && targets[i].HasSubjectBinding) continue;
                targets[i].ApplySubject(roster[i]);
                aligned++;
            }
            bool metadataSaved = true;
            string persistError = null;
            if (aligned > 0)
            {
                metadataSaved = PersistExportMetadata(out persistError);
                RefreshTrialDetailPreview();
            }
            if (!metadataSaved)
                SetMetadataPersistFailure(persistError);
            else
                SetStatus($"已对齐 {aligned} 场，保留已有绑定 {count - aligned} 场，名单未覆盖 {targets.Count - count} 场。", success: true);
        }

        private void SelectAllSessions(object sender, RoutedEventArgs args)
        {
            SetAllSelections(true);
        }

        private void ClearSessionSelection(object sender, RoutedEventArgs args)
        {
            SetAllSelections(false);
        }

        private void SetAllSelections(bool value)
        {
            changingAllSelections = true;
            try
            {
                foreach (var session in sessions) session.IsSelected = value;
            }
            finally
            {
                changingAllSelections = false;
                UpdateExportSummary();
            }
        }

        private void SessionsGridSelectionChanged(object sender, SelectionChangedEventArgs args)
        {
            RefreshTrialDetailPreview();
        }

        private void SessionsGridCellEditEnding(object sender, DataGridCellEditEndingEventArgs args)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!PersistExportMetadata(out string persistError))
                    SetMetadataPersistFailure(persistError);
                RefreshTrialDetailPreview();
            }));
        }

        private void RefreshTrialDetailPreview()
        {
            TrialDetailGrid.Columns.Clear();
            TrialDetailGrid.ItemsSource = null;

            if (!(SessionsGrid.SelectedItem is TrialSessionItem session))
            {
                EmptyDetailHint.Visibility = Visibility.Visible;
                TrialDetailSummary.Text = "";
                return;
            }

            EmptyDetailHint.Visibility = Visibility.Collapsed;
            var columns = new List<string> { "Trial", "SubjectUID", "StudentId", "Target", "RESP", "RT_ms", "ACC", "OriginalValidRT", "DesktopValidRT", "FilterReason", "AppliedMinRT_ms", "AppliedMaxRT_ms", "TargetOnsetUTC", "ResponseUTC" };
            foreach (string raw in session.Parsed.RawHeaders)
            {
                string key = TrialXlsxWriter.RawColumnKey(raw);
                if (!columns.Contains(key, StringComparer.OrdinalIgnoreCase))
                    columns.Add(key);
            }

            var table = new DataTable();
            for (int i = 0; i < columns.Count; i++)
            {
                string colKey = columns[i];
                string safeName = $"C{i}";
                table.Columns.Add(safeName, typeof(string));
                TrialDetailGrid.Columns.Add(new DataGridTextColumn
                {
                    Header = TrialFieldCatalog.Describe(colKey).ChineseLabel,
                    Binding = new Binding(safeName),
                    Width = DataGridLength.Auto
                });
            }

            foreach (var row in session.Parsed.Rows)
            {
                var dr = table.NewRow();
                for (int i = 0; i < columns.Count; i++)
                    dr[i] = TrialXlsxWriter.ResolveCellValue(session, row, columns[i]);
                table.Rows.Add(dr);
            }

            TrialDetailGrid.ItemsSource = table.DefaultView;
            TrialDetailSummary.Text = $"{session.ExperimentMode} · 共 {session.TotalTrials} 试次 / 有效 {session.ValidTrials} / 剔除 {session.ExcludeRateText}";
        }

        private async void ExportSelectedSingleExcels(object sender, RoutedEventArgs args)
        {
            if (IsBusy || !TryReadFilter(out var filter)) return;
            var chosen = sessions.Where(s => s.IsSelected).ToList();
            if (chosen.Count == 0)
            {
                SetStatus("请先勾选至少一场要导出的实验记录。", true);
                return;
            }

            string batchDir = Path.Combine(ExcelOutputDir, "单场导出_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
            bool metadataSaved = PersistExportMetadata(out string persistError);
            SetStatus($"正在导出 {chosen.Count} 份单场 Excel（含有效数据、全部原始、统计汇总、数据来源说明 4 张表）…");
            Exception permissionError = null;
            try
            {
                SetExportBusy(true);
                var snapshots = chosen.Select(s => s.CreateExportSnapshot(filter)).ToList();
                await Task.Run(() =>
                {
                    foreach (var s in snapshots)
                        TrialXlsxWriter.ExportSingleSession(s, filter, batchDir);
                });
                lastExportOutputDir = batchDir;
                string successMessage = $"导出成功！已生成 {chosen.Count} 份独立 Excel 和中文 CSV：{batchDir}";
                if (metadataSaved)
                    SetStatus(successMessage, success: true);
                else
                    SetStatus($"{successMessage}；已在当前窗口应用，但保存到仓库失败：{persistError}", true);
            }
            catch (Exception ex)
            {
                permissionError = ex;
                SetStatus(metadataSaved
                    ? $"单场导出失败：{ex.Message}"
                    : $"单场导出失败：{ex.Message}；已在当前窗口应用，但保存到仓库失败：{persistError}", true);
            }
            finally { SetExportBusy(false); }
            PromptForPermissionIfNeeded("导出 Excel 文件", permissionError);
        }

        private async void ExportSelectedMergedExcel(object sender, RoutedEventArgs args)
        {
            if (IsBusy || !TryReadFilter(out var filter)) return;
            var chosen = sessions.Where(s => s.IsSelected).ToList();
            if (chosen.Count == 0)
            {
                SetStatus("请先勾选至少一场要合并的实验记录。", true);
                return;
            }

            try { Directory.CreateDirectory(ExcelOutputDir); }
            catch (Exception ex)
            {
                SetStatus($"创建 Excel 目录失败：{ex.Message}", true);
                PromptForPermissionIfNeeded("导出 Excel 文件", ex);
                return;
            }
            var dialog = new SaveFileDialog
            {
                Title = "保存合并后的总 Excel 表",
                Filter = "Excel 工作簿 (*.xlsx)|*.xlsx",
                InitialDirectory = ExcelOutputDir,
                FileName = $"ABias_合并实验数据_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx"
            };
            if (dialog.ShowDialog(this) != true) return;

            bool metadataSaved = PersistExportMetadata(out string persistError);
            SetStatus($"正在合并 {chosen.Count} 场记录到总 Excel 表…");
            Exception permissionError = null;
            try
            {
                SetExportBusy(true);
                string fileName = dialog.FileName;
                var snapshots = chosen.Select(s => s.CreateExportSnapshot(filter)).ToList();
                await Task.Run(() => TrialXlsxWriter.ExportMergedSessions(snapshots, filter, fileName));
                lastExportOutputDir = Path.GetDirectoryName(fileName);
                string successMessage = $"合并导出成功：{fileName}（含有效数据、全部原始、各场次统计、数据来源说明 4 张表）。";
                if (metadataSaved)
                    SetStatus(successMessage, success: true);
                else
                    SetStatus($"{successMessage}；已在当前窗口应用，但保存到仓库失败：{persistError}", true);
            }
            catch (Exception ex)
            {
                permissionError = ex;
                SetStatus(metadataSaved
                    ? $"合并导出失败：{ex.Message}"
                    : $"合并导出失败：{ex.Message}；已在当前窗口应用，但保存到仓库失败：{persistError}", true);
            }
            finally { SetExportBusy(false); }
            PromptForPermissionIfNeeded("导出 Excel 文件", permissionError);
        }

        private void OpenExportOutputDir(object sender, RoutedEventArgs args)
        {
            string target = !string.IsNullOrWhiteSpace(lastExportOutputDir) && Directory.Exists(lastExportOutputDir)
                ? lastExportOutputDir
                : Directory.Exists(ExcelOutputDir) ? ExcelOutputDir : ExportDirBox.Text.Trim();
            if (Directory.Exists(target))
                Process.Start("explorer.exe", "\"" + target + "\"");
            else
                SetStatus("导出目录尚未创建，请先拉取或导出数据。", true);
        }

        private void SessionPropertyChanged(object sender, PropertyChangedEventArgs args)
        {
            if (!changingAllSelections && args.PropertyName == nameof(TrialSessionItem.IsSelected))
                UpdateExportSummary();
        }

        private void UpdateExportSummary()
        {
            EmptySessionsHint.Visibility = sessions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            int selected = sessions.Count(s => s.IsSelected);
            int totalTrials = sessions.Sum(s => s.TotalTrials);
            ExportSessionSummary.Text = sessions.Count == 0
                ? ""
                : $"共 {sessions.Count} 场（已勾选 {selected} 场，累计 {totalTrials} 试次）";
        }

        private bool PersistExportMetadata(out string errorMessage)
        {
            errorMessage = null;
            if (exportMetadataLoadFailed)
            {
                errorMessage = "上次读取仓库元数据失败，为避免覆盖原数据已暂停写回；请修复元数据文件后重新加载仓库。";
                return false;
            }
            if (!exportWorkspaceLoaded ||
                !string.Equals(loadedWorkspaceRoot, ExportDirBox.Text.Trim(), StringComparison.OrdinalIgnoreCase))
                return true;

            try
            {
                exportMetadata.Roster = roster.ToList();
                var current = sessions.Select(s => s.ToMetadata()).ToList();
                // Keep bindings for temporarily unavailable files and CSVs rejected on load.
                var names = new HashSet<string>(current.Select(m => m.FileName), StringComparer.OrdinalIgnoreCase);
                current.AddRange(exportMetadata.Sessions.Where(m => !names.Contains(m.FileName)));
                exportMetadata.Sessions = current;
                SubjectRosterService.SaveMetadata(loadedWorkspaceRoot, exportMetadata);
                return true;
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
                return false;
            }
        }

        private void SetMetadataPersistFailure(string errorMessage)
        {
            SetStatus($"已在当前窗口应用，但保存到仓库失败：{errorMessage}", true);
        }

        #endregion

        private static bool IsRunningAsAdministrator()
        {
            try
            {
                using (var identity = WindowsIdentity.GetCurrent())
                {
                    var principal = new WindowsPrincipal(identity);
                    return principal.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch
            {
                return false;
            }
        }

        private static UnauthorizedAccessException FindPermissionException(Exception ex)
        {
            if (ex == null)
                return null;
            var visited = new HashSet<Exception>();
            var pending = new Queue<Exception>();
            pending.Enqueue(ex);
            while (pending.Count > 0)
            {
                Exception current = pending.Dequeue();
                if (current == null || !visited.Add(current))
                    continue;
                if (current is UnauthorizedAccessException unauthorized)
                    return unauthorized;
                if (current is AggregateException aggregate)
                {
                    foreach (Exception inner in aggregate.InnerExceptions)
                    {
                        if (inner != null)
                            pending.Enqueue(inner);
                    }
                }
                if (current.InnerException != null)
                    pending.Enqueue(current.InnerException);
            }
            return null;
        }

        private void PromptForPermissionIfNeeded(string operationName, Exception ex)
        {
            UnauthorizedAccessException permEx = FindPermissionException(ex);
            if (permEx == null)
                return;

            if (!IsRunningAsAdministrator())
            {
                var result = MessageBox.Show(this,
                    $"{operationName}失败，系统或安全软件拦截了对目标路径的写入权限：\n\n{permEx.Message}\n\n建议解决方法：\n1. 点击「是」，以管理员身份重启本程序获取权限；\n2. 如仍被拦截，请在 Windows 安全中心（受控文件夹访问）或杀毒软件中将 ABiasMaterials.exe 加入信任，或将保存目录换到 D 盘普通文件夹。",
                    "需要文件夹写入权限", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (result != MessageBoxResult.Yes)
                    return;

                try
                {
                    string exePath = Assembly.GetEntryAssembly()?.Location ?? Process.GetCurrentProcess().MainModule.FileName;
                    if (string.IsNullOrWhiteSpace(exePath))
                    {
                        SetStatus("未能定位程序路径，请手动右键程序选择「以管理员身份运行」。", true);
                        return;
                    }
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = exePath,
                        UseShellExecute = true,
                        Verb = "runas"
                    });
                    Application.Current.Shutdown();
                }
                catch (Win32Exception win32) when (win32.NativeErrorCode == 1223)
                {
                    SetStatus("已取消管理员授权。你也可以手动右键程序选择「以管理员身份运行」。", true);
                }
                catch (Exception startError)
                {
                    SetStatus($"无法以管理员身份重启：{startError.Message}。请手动右键程序选择「以管理员身份运行」。", true);
                }
                return;
            }

            MessageBox.Show(this,
                $"{operationName}失败：当前已以管理员身份运行，但写入仍被系统或安全软件拦截：\n\n{permEx.Message}\n\n请检查 Windows 安全中心「受控文件夹访问」或杀毒软件白名单，将 ABiasMaterials.exe 加入信任，或将保存目录更换到 D 盘普通文件夹后重试。",
                "文件夹写入权限被拦截", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        protected override void OnClosing(CancelEventArgs args)
        {
            if (IsBusy)
            {
                args.Cancel = true;
                SetStatus("请等当前导入/导出/推送任务结束后再关闭。");
                return;
            }
            if (!PersistExportMetadata(out string persistError))
                SetStatus($"关闭前保存仓库元数据失败：{persistError}", true);
            wirelessServer.Dispose();
            base.OnClosing(args);
        }

        private void SetStatus(string text, bool error = false, bool success = false)
        {
            Status.Text = text;
            Status.ToolTip = text;
            Status.SetResourceReference(TextBlock.ForegroundProperty, error ? "StatusErrorBrush" : success ? "StatusSuccessBrush" : "PaperBrush");
            StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, error ? "ErrorDotBrush" : success ? "SuccessDotBrush" : "StatusDotBrush");
            StatusHalo.SetResourceReference(Border.BackgroundProperty, error ? "ErrorHaloBrush" : success ? "SuccessGlassBrush" : "StatusHaloBrush");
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
