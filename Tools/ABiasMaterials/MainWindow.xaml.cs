using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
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
        private int usbRefreshInFlight;
        private int previewRevision;
        private int imageRevision;
        private string savedFolder;
        private CsvTable currentTable;
        private bool imageRootAutoInferred;
        private CsvSourceSignature importedCsvSignature;
        private AppPreferences preferences;
        private bool adbMissing;
        private string picoStatusError = "";
        private bool suppressPlanAutoSave;
        private bool suppressFilterEvents;
        private bool suppressWirelessIpSelection;
        private bool suppressSharedDeviceSelection;
        private bool paramsAutoSaveInFlight;
        private bool paramsAutoSaveDirty;
        private bool initializedAutoFeatures;
        private bool autoPullInProgress;
        private bool autoAlignedSessions;
        private bool networkAddressSubscribed;
        private readonly HashSet<string> autoPulledDevices = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private DispatcherTimer devicePollTimer;
        private DispatcherTimer planSaveTimer;
        private DispatcherTimer paramsSaveTimer;
        private DispatcherTimer filterSaveTimer;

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
            preferences = AppPreferences.Load();
            WindowContent.SizeChanged += (s, e) =>
            {
                UpdateHeaderResponsiveLayout(e.NewSize.Width);
            };
            Width = Math.Min(Width, SystemParameters.WorkArea.Width);
            Height = Math.Min(Height, SystemParameters.WorkArea.Height);
            StateChanged += (s, e) => UpdateWindowLayout();
            DpiChanged += (s, e) => ScheduleWindowLayoutUpdate();
            LocationChanged += (s, e) => ScheduleWindowLayoutUpdate();
            DestinationPath.Text = LocalInstallation.GetLibrary();
            ExportDirBox.Text = LocalInstallation.GetExportWorkspace();

            suppressPlanAutoSave = true;
            try
            {
                OrderModeCombo.SelectedIndex = string.Equals(preferences.OrderMode, "sequential",
                    StringComparison.OrdinalIgnoreCase) ? 1 : 0;
                LoopEnabledCheck.IsChecked = preferences.LoopEnabled;
                LoopCountBox.Text = Math.Max(1, Math.Min(100, preferences.LoopCount)).ToString(CultureInfo.InvariantCulture);
                AvoidAdjacentRepeatCheck.IsChecked = preferences.AvoidAdjacentRepeat;
                RandomSeedBox.Text = Math.Max(0, preferences.Seed).ToString(CultureInfo.InvariantCulture);
            }
            finally
            {
                suppressPlanAutoSave = false;
            }
            UpdateLoopCountAvailability();

            RequirePairCodeCheck.IsChecked = preferences.RequirePairCode;
            PairCodeBox.Text = preferences.PairCode;

            suppressFilterEvents = true;
            try
            {
                UseRecordThresholdCheck.IsChecked = preferences.UseRecordThresholds;
                MinRtBox.Text = preferences.CustomMinRtMs.ToString("0.###", CultureInfo.InvariantCulture);
                MaxRtBox.Text = preferences.CustomMaxRtMs.ToString("0.###", CultureInfo.InvariantCulture);
                ExcludeTimeoutCheck.IsChecked = preferences.ExcludeTimeout;
                EnforceTargetLimitCheck.IsChecked = preferences.EnforceTargetLimit;
            }
            finally
            {
                suppressFilterEvents = false;
            }
            activeFilter = new TrialFilterSettings
            {
                UseRecordThresholds = preferences.UseRecordThresholds,
                CustomMinRtMs = preferences.CustomMinRtMs,
                CustomMaxRtMs = preferences.CustomMaxRtMs,
                ExcludeTimeout = preferences.ExcludeTimeout,
                EnforceTargetLimit = preferences.EnforceTargetLimit
            };
            UpdateFilterInputState();

            LoadExperimentConfig();
            AttachParamsChangeHandlers();
            UpdateParamsEnabledVisual();
            SessionsGrid.ItemsSource = sessions;

            wirelessServer.FileReceived += OnWirelessFileReceived;
            wirelessServer.LogMessage += OnWirelessLogMessage;

            planSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            planSaveTimer.Tick += (s, e) =>
            {
                if (!ready) { planSaveTimer.Stop(); return; }
                if (IsBusy) return; // Defer while busy so the timer retries after the operation finishes.
                planSaveTimer.Stop();
                AutoSavePlanNow();
            };
            paramsSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            paramsSaveTimer.Tick += (s, e) =>
            {
                if (!ready) { paramsSaveTimer.Stop(); return; }
                if (IsBusy) return; // Defer while busy so the timer retries after the operation finishes.
                paramsSaveTimer.Stop();
                AutoSaveExperimentConfig();
            };
            filterSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            filterSaveTimer.Tick += (s, e) =>
            {
                if (!ready) { filterSaveTimer.Stop(); return; }
                if (IsBusy) return; // Defer while busy so the timer retries after the operation finishes.
                filterSaveTimer.Stop();
                ApplyFilterFromControls(true);
            };

            devicePollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            devicePollTimer.Tick += async (s, e) =>
            {
                if (!ready || IsBusy || WindowState == WindowState.Minimized || !IsActive) return;
                await RefreshPicoDevicesAsync(false);
            };
            devicePollTimer.Start();

            NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
            networkAddressSubscribed = true;

            adbMissing = PicoAdbSync.LocateAdb(LocalInstallation.GetCustomAdbPath()) == null;
            UpdatePicoStatusUi();
            UpdateReceiverButton();

            ready = true;
            UpdateLoopCountAvailability();
            TryReloadPublishedDatasets(null, out _, out _);
            UpdatePlannedTrialsSummary();
            UpdateExportSummary();
            UpdateImportButton();
            Loaded += async (s, e) => await RunInitialAutoFeaturesAsync();
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            glass = new GlassWindowHelper(this, CanvasLayer);
            glass.RegisterSessionNotification();
            glass.LayoutChanged += ScheduleWindowLayoutUpdate;
            glass.GlassChanged += ApplyBackdrop;
            glass.DeviceChanged += OnUsbDevicesChanged;
            UpdateWindowLayout();
        }

        private async void OnUsbDevicesChanged()
        {
            if (!ready || IsBusy) return;
            await RefreshPicoDevicesAsync(false);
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

        private void UpdateHeaderResponsiveLayout(double width)
        {
            if (width <= 0) width = WindowContent.ActualWidth;
            if (width <= 0) width = ActualWidth;
            if (width <= 0) return;
            HeaderWordmark.Visibility = width < 1050 ? Visibility.Collapsed : Visibility.Visible;
            double reserve = SharedDeviceCombo.Visibility == Visibility.Visible ? 860 : 500;
            NavigationStrip.MaxWidth = Math.Max(240, width - reserve);
            ParamsFooterButtons.MaxWidth = Math.Max(360, width - 265);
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

        #region Original Material Import Workspace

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
                SetStatus("图片目录已选择。可以导入材料包。");
            }
            UpdateImportButton();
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
            currentTable = null;
            UpdatePlannedTrialsSummary();
            UpdateImportButton();
            Issues.Visibility = Visibility.Collapsed;
            PreviewGrid.ItemsSource = null;
            PreviewGrid.Columns.Clear();
            Summary.Text = "";
            EmptyTable.Text = "选择表格后预览表头和试次";
            EmptyTable.Visibility = Visibility.Visible;
            EmptyImages.Visibility = Visibility.Visible;

            if (!string.IsNullOrWhiteSpace(CsvPath.Text))
            {
                string selectedCsv = CsvPath.Text;
                try
                {
                    string existingRoot = ImageRootPath.Text;
                    bool existingRootAutoInferred = imageRootAutoInferred;
                    var (table, root) = await Task.Run(() =>
                    {
                        var preview = MaterialImporter.PreviewCsv(selectedCsv, true);
                        string firstImage = preview.Rows.Count > 0 && preview.Rows[0].Images.Count > 0
                            ? preview.Rows[0].Images[0].Path : null;
                        string inferred = string.IsNullOrEmpty(firstImage)
                            ? null
                            : InferImageRoot(selectedCsv, existingRoot, existingRootAutoInferred, firstImage);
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
                    UpdatePlannedTrialsSummary();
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
                    UpdatePlannedTrialsSummary();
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
            SetStatus(ImportButton.IsEnabled ? "准备好后，点击「导入材料包」。" : "请选择试次表和所需的图片目录。");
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
            string root = ImageRootPath.Text;
            var images = new List<(string File, string Label)>();
            if (currentTable != null &&
                PreviewGrid.SelectedItem is CsvRow row && !string.IsNullOrWhiteSpace(root))
            {
                for (int i = 0; i < row.Images.Count; i++)
                {
                    string name = row.Images[i].Path;
                    string header = i < currentTable.Headers.Length ? currentTable.Headers[i] : "";
                    images.Add((name, $"{header}  {name}"));
                }
            }

            ImageTiles.ItemsSource = null;
            EmptyImages.Text = "选择一行并提供图片后预览。";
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
            bool hasSource = currentTable != null && !string.IsNullOrWhiteSpace(ImageRootPath.Text);
            ImportButton.IsEnabled = !IsBusy && hasSource && !string.IsNullOrWhiteSpace(DestinationPath.Text);
            if (PushDatasetToPicoButton != null)
                PushDatasetToPicoButton.IsEnabled = !IsBusy &&
                    (currentTable != null || PublishedDatasetsCombo.SelectedItem != null);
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
            SetImportBusy(true);
            Exception permissionError = null;
            try
            {
                var result = await ImportCurrentTableCoreAsync();
                permissionError = result.PermissionError;
                if (result.Success)
                    SchedulePlanAutoSave();
            }
            finally
            {
                SetImportBusy(false);
                UpdateImportButton();
                UpdatePlannedTrialsSummary();
            }
            PromptForPermissionIfNeeded("导入材料文件", permissionError);
        }

        private async Task<(bool Success, Exception PermissionError)> ImportCurrentTableCoreAsync()
        {
            var request = new ImportRequest(ImportMode.Dataset, CsvPath.Text, ImageRootPath.Text,
                Array.Empty<string>(), DestinationPath.Text);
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
                    importedCsvSignature = null;
                    ShowIssues(outcome.Issues);
                    SetStatus($"导入未完成，发现 {outcome.Issues.Count} 个问题。", true);
                    string permissionIssue = outcome.Issues.FirstOrDefault(i =>
                        !string.IsNullOrEmpty(i) &&
                        (i.Contains("访问被拒绝") || i.IndexOf("denied", StringComparison.OrdinalIgnoreCase) >= 0));
                    if (permissionIssue != null)
                        permissionError = new UnauthorizedAccessException(permissionIssue);
                    return (false, permissionError);
                }
                savedFolder = outcome.DirectoryPath;
                OpenResult.IsEnabled = true;
                TryRememberDestination();
                string importedId = GetImportedDatasetId(outcome.DirectoryPath);
                bool datasetListFailed = !TryReloadPublishedDatasets(
                    importedId, out _, out string datasetListError);
                if (datasetListFailed)
                {
                    importedCsvSignature = null;
                    SetStatus($"导入成功，但材料包列表刷新失败：{datasetListError}；请手动刷新列表并核对后再同步。", true);
                    return (false, permissionError);
                }
                var selectedDataset = PublishedDatasetsCombo.SelectedItem as LocalDatasetEntry;
                bool selectedImported = !string.IsNullOrWhiteSpace(importedId) &&
                    selectedDataset != null &&
                    string.Equals(selectedDataset.DatasetId, importedId, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(NormalizePath(selectedDataset.DirectoryPath),
                        NormalizePath(outcome.DirectoryPath), StringComparison.OrdinalIgnoreCase);
                if (!selectedImported)
                {
                    importedCsvSignature = null;
                    SetStatus("导入成功，但未能在已发布材料包列表中选中新导入的材料包；请手动刷新列表并核对后再同步。", true);
                    return (false, permissionError);
                }
                importedCsvSignature = CaptureCsvSourceSignature(CsvPath.Text, ImageRootPath.Text);
                string details = $"{outcome.TrialCount} 条试次，{outcome.ImageCount} 张图片";
                SetStatus($"已导入 {details}。可打开保存位置查看。", success: true);
                return (true, null);
            }
            catch (Exception ex)
            {
                importedCsvSignature = null;
                permissionError = ex;
                ShowIssues(new[] { ex.Message });
                SetStatus($"导入失败：{ex.Message}", true);
                return (false, permissionError);
            }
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

            var currentList = PublishedDatasetsCombo.ItemsSource as List<LocalDatasetEntry>;
            bool sameList = currentList != null && currentList.Count == list.Count;
            if (sameList)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var a = currentList[i];
                    var b = list[i];
                    if (!string.Equals(a.DatasetId, b.DatasetId, StringComparison.OrdinalIgnoreCase) ||
                        a.Version != b.Version ||
                        !string.Equals(a.DirectoryPath, b.DirectoryPath, StringComparison.OrdinalIgnoreCase))
                    {
                        sameList = false;
                        break;
                    }
                }
            }
            if (sameList && string.IsNullOrWhiteSpace(preferredDatasetId) &&
                PublishedDatasetsCombo.SelectedItem is LocalDatasetEntry)
            {
                count = list.Count;
                UpdateImportButton();
                UpdatePlannedTrialsSummary();
                return true;
            }

            bool previousSuppress = suppressPlanAutoSave;
            suppressPlanAutoSave = true;
            try
            {
                PublishedDatasetsCombo.ItemsSource = null;
                PublishedDatasetsCombo.ItemsSource = list;
                count = list.Count;
                if (list.Count == 0)
                {
                    UpdatePlannedTrialsSummary();
                    return true;
                }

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
            }
            finally
            {
                suppressPlanAutoSave = previousSuppress;
            }
            UpdateImportButton();
            UpdatePlannedTrialsSummary();
            return true;
        }

        private void PublishedDatasetsDropDownOpened(object sender, EventArgs args)
        {
            if (!ready || IsBusy) return;
            if (!TryReloadPublishedDatasets(null, out _, out string errorMessage))
                SetStatus($"读取已发布材料包列表失败：{errorMessage}", true);
        }

        private void PlanSelectionChanged(object sender, SelectionChangedEventArgs args)
        {
            if (!ready) return;
            UpdatePlannedTrialsSummary();
            if (suppressPlanAutoSave) return;
            UpdateImportButton();
            SchedulePlanAutoSave();
        }

        private void PlanTextChanged(object sender, TextChangedEventArgs args)
        {
            if (!ready) return;
            UpdatePlannedTrialsSummary();
            if (suppressPlanAutoSave) return;
            SchedulePlanAutoSave();
        }

        private void PlanCheckChanged(object sender, RoutedEventArgs args)
        {
            if (!ready) return;
            UpdateLoopCountAvailability();
            UpdatePlannedTrialsSummary();
            if (suppressPlanAutoSave) return;
            SchedulePlanAutoSave();
        }

        private void UpdateLoopCountAvailability()
        {
            bool enabled = LoopEnabledCheck.IsChecked == true;
            LoopCountBox.IsEnabled = enabled;
            LoopCountBox.Opacity = enabled ? 1.0 : 0.48;
        }

        private bool IsPreviewTablePendingImport()
        {
            if (currentTable == null || string.IsNullOrWhiteSpace(CsvPath.Text)) return false;
            if (importedCsvSignature == null) return true;
            return !SameSourceSignature(importedCsvSignature,
                CaptureCsvSourceSignature(CsvPath.Text, ImageRootPath.Text));
        }

        private void UpdatePlannedTrialsSummary()
        {
            if (PlannedTrialsSummary == null) return;
            LocalDatasetEntry selected = PublishedDatasetsCombo.SelectedItem as LocalDatasetEntry;
            bool pendingTable = IsPreviewTablePendingImport();
            int rows = 0;
            if (currentTable != null && (pendingTable || selected == null || selected.TrialCount <= 0))
                rows = currentTable.Rows.Count;
            else if (selected != null && selected.TrialCount > 0)
                rows = selected.TrialCount;
            else if (currentTable != null)
                rows = currentTable.Rows.Count;
            if (rows <= 0)
            {
                PlannedTrialsSummary.Text = "导入或选择点探测材料包后显示预计总试次";
                return;
            }
            bool loopEnabled = LoopEnabledCheck.IsChecked == true;
            int loopCount = 1;
            if (loopEnabled &&
                (!int.TryParse(LoopCountBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out loopCount) ||
                 loopCount < 1 || loopCount > 100))
            {
                PlannedTrialsSummary.Text = "预计总试次：请先填写 1~100 的循环次数";
                return;
            }
            long rounds = loopEnabled ? loopCount : 1;
            long total = (long)rows * rounds;
            PlannedTrialsSummary.Text = $"预计总试次：{rows} 题 × {rounds} 轮 = {total} 题（头显跑完自动结束）";
        }

        private void SchedulePlanAutoSave()
        {
            if (!ready || suppressPlanAutoSave) return;
            planSaveTimer?.Stop();
            planSaveTimer?.Start();
        }

        private bool TryBuildActivePlanCore(out LocalDatasetEntry dataset, out DotProbeActivePlan plan, out string error)
        {
            plan = null;
            error = null;
            dataset = PublishedDatasetsCombo.SelectedItem as LocalDatasetEntry;
            if (dataset == null)
            {
                error = "请先在下拉框中选择已发布的点探测材料包。";
                return false;
            }
            if (dataset.ExperimentType != "dotProbe")
            {
                error = "点探测运行计划只能使用点探测材料包。";
                return false;
            }
            if (!int.TryParse(LoopCountBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int loopCount) ||
                loopCount < 1 || loopCount > 100)
            {
                error = "循环次数须填写 1 到 100 之间的整数。";
                return false;
            }
            if (!int.TryParse(RandomSeedBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int seed) || seed < 0)
            {
                error = "随机种子须填写 0 或正整数（0 表示每次自动随机）。";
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

        private bool TryBuildActivePlan(out LocalDatasetEntry dataset, out DotProbeActivePlan plan)
        {
            if (!TryBuildActivePlanCore(out dataset, out plan, out string error))
            {
                SetStatus(error, true);
                return false;
            }
            return true;
        }

        private static string DescribeActivePlan(DotProbeActivePlan plan)
        {
            string mode = plan.OrderMode == "sequential" ? "顺序读取" : "随机读取";
            string loop = plan.LoopEnabled ? $"循环 {plan.LoopCount} 次" : "不循环";
            string adjacent = plan.AvoidAdjacentRepeat ? "防跨轮连号" : "不防跨轮连号";
            return $"{mode}，{loop}，{adjacent}，随机种子 {plan.Seed}";
        }

        private void SavePlanPreferences(DotProbeActivePlan plan)
        {
            if (preferences == null || plan == null) return;
            preferences.OrderMode = plan.OrderMode;
            preferences.LoopEnabled = plan.LoopEnabled;
            preferences.LoopCount = plan.LoopCount;
            preferences.AvoidAdjacentRepeat = plan.AvoidAdjacentRepeat;
            preferences.Seed = plan.Seed;
            preferences.Save();
        }

        private void AutoSavePlanNow(bool silent = false)
        {
            if (!ready) return;
            if (!TryBuildActivePlanCore(out var dataset, out var plan, out string error))
            {
                if (dataset == null && TryReadPlanNumbers(out int loopCount, out int seed))
                {
                    SavePlanPreferences(new DotProbeActivePlan
                    {
                        OrderMode = OrderModeCombo.SelectedIndex == 1 ? "sequential" : "random",
                        LoopEnabled = LoopEnabledCheck.IsChecked == true,
                        LoopCount = loopCount,
                        AvoidAdjacentRepeat = AvoidAdjacentRepeatCheck.IsChecked == true,
                        Seed = seed
                    });
                }
                if (!silent && dataset != null)
                    SetStatus($"出题计划未保存：{error}", true);
                return;
            }
            SavePlanPreferences(plan);
            string root = DestinationPath.Text?.Trim() ?? "";
            Exception permissionError = null;
            try
            {
                if (string.IsNullOrWhiteSpace(root))
                    throw new InvalidOperationException("请先选择保存位置。");
                PicoAdbSync.WriteActivePlanFile(root, dataset, plan);
                if (!silent)
                    SetStatus("出题计划已自动保存。", success: true);
            }
            catch (Exception ex)
            {
                permissionError = ex;
                if (!silent)
                    SetStatus($"出题计划自动保存失败：{ex.Message}", true);
            }
            if (permissionError != null && !silent)
                PromptForPermissionIfNeeded("保存出题计划", permissionError);
        }

        private bool TryReadPlanNumbers(out int loopCount, out int seed)
        {
            loopCount = 0;
            seed = 0;
            return int.TryParse(LoopCountBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out loopCount) &&
                loopCount >= 1 && loopCount <= 100 &&
                int.TryParse(RandomSeedBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out seed) &&
                seed >= 0;
        }

        private static string BuildLocalWarning(Exception planError, Exception configError, string configValidationError)
        {
            var notes = new List<string>();
            if (planError != null)
                notes.Add($"本地 active_plan.json 保存失败：{planError.Message}");
            if (configError != null)
                notes.Add($"本地 experiment_config.json 保存失败：{configError.Message}");
            if (!string.IsNullOrWhiteSpace(configValidationError))
                notes.Add($"实验参数校验未通过：{configValidationError}");
            return notes.Count == 0 ? "" : "；" + string.Join("；", notes);
        }

        private async void PushDatasetToPico(object sender, RoutedEventArgs args)
        {
            if (IsBusy) return;
            if (!int.TryParse(LoopCountBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int loopCount) ||
                loopCount < 1 || loopCount > 100)
            {
                SetStatus("循环次数须填写 1 到 100 之间的整数。", true);
                return;
            }
            if (!int.TryParse(RandomSeedBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int seed) || seed < 0)
            {
                SetStatus("随机种子须填写 0 或正整数（0 表示每次自动随机）。", true);
                return;
            }

            bool hasCsvPath = !string.IsNullOrWhiteSpace(CsvPath.Text);
            if (hasCsvPath && currentTable == null)
            {
                SetStatus("当前试次表尚未通过预览校验，请先修正表格或重新选择后再同步。", true);
                return;
            }
            bool csvChanged = hasCsvPath &&
                !SameSourceSignature(importedCsvSignature,
                    CaptureCsvSourceSignature(CsvPath.Text, ImageRootPath.Text));
            bool needsImport = currentTable != null && csvChanged;
            if (needsImport && (string.IsNullOrWhiteSpace(ImageRootPath.Text) || string.IsNullOrWhiteSpace(DestinationPath.Text)))
            {
                SetStatus("请先补全图片目录与保存位置，再导入并同步。", true);
                return;
            }
            if (!needsImport && currentTable == null && PublishedDatasetsCombo.SelectedItem == null)
            {
                SetStatus("请先选择试次表导入材料包，或在下拉框中选择已发布的材料包。", true);
                return;
            }

            planSaveTimer?.Stop();
            paramsSaveTimer?.Stop();
            string localRoot = DestinationPath.Text.Trim();
            SetPushBusy(true);
            SetStatus(needsImport ? "正在先导入新试次表…" : "正在准备一键同步到 PICO…");
            Exception permissionError = null;
            string finalMessage = null;
            bool finalError = false;
            bool finalSuccess = false;
            try
            {
                bool aborted = false;
                if (needsImport)
                {
                    var importResult = await ImportCurrentTableCoreAsync();
                    if (importResult.PermissionError != null) permissionError = importResult.PermissionError;
                    if (!importResult.Success) aborted = true;
                }

                if (!aborted)
                {
                    if (!TryBuildActivePlanCore(out var dataset, out var plan, out string planError))
                    {
                        SetStatus(planError, true);
                        aborted = true;
                    }
                    else
                    {
                        Exception localPlanError = null;
                        try { PicoAdbSync.WriteActivePlanFile(localRoot, dataset, plan); }
                        catch (Exception ex) { localPlanError = ex; }

                        Exception localConfigError = null;
                        string configValidationError = null;
                        ExperimentRuntimeConfig config = ReadExperimentConfig();
                        if (!config.Validate(out string cfgError))
                            configValidationError = cfgError;
                        else
                        {
                            try { PicoAdbSync.WriteLocalExperimentConfig(localRoot, config); }
                            catch (Exception ex) { localConfigError = ex; }
                        }
                        if (permissionError == null)
                            permissionError = localPlanError ?? localConfigError;
                        SavePlanPreferences(plan);

                        string localWarning = BuildLocalWarning(localPlanError, localConfigError, configValidationError);
                        string importSavePrefix = localWarning.Length > 0
                            ? "部分成功：材料已导入，但本地保存或校验未通过"
                            : "已导入并保存到本地";
                        string adbPath = PicoAdbSync.LocateAdb(LocalInstallation.GetCustomAdbPath());
                        PicoDeviceInfo targetDevice = null;
                        string deviceIssue = null;
                        if (adbPath != null)
                            targetDevice = GetTargetPicoDevice(out deviceIssue);

                        if (adbPath == null || targetDevice == null)
                        {
                            if (adbPath == null)
                            {
                                finalMessage = importSavePrefix +
                                    "；缺少 ADB，请点击顶栏状态胶囊指定 adb.exe 后再同步。" + localWarning;
                                finalError = true;
                            }
                            else if (detectedDevices.Count == 0)
                            {
                                finalMessage = importSavePrefix +
                                    "；连接 PICO 后再点一次即可一键同步。" + localWarning;
                                finalError = localWarning.Length > 0;
                                finalSuccess = !finalError;
                            }
                            else
                            {
                                finalMessage = $"{importSavePrefix}；{deviceIssue}，再点一次即可一键同步。" + localWarning;
                                finalError = localWarning.Length > 0;
                            }
                        }
                        else
                        {
                            Exception remoteError = null;
                            string serial = targetDevice.Serial;
                            string datasetId = dataset.DatasetId;
                            int datasetVersion = dataset.Version;
                            bool pushConfig = configValidationError == null;
                            try
                            {
                                await Task.Run(() =>
                                {
                                    if (!PicoAdbSync.IsPackageInstalled(adbPath, serial, "com.abias.picogame"))
                                        throw new IOException("目标设备未安装 ABias 应用（com.abias.picogame），请先在目标 PICO 头显安装应用后再推送。");
                                    bool samePushed = string.Equals(preferences.LastPushedDeviceSerial, serial, StringComparison.OrdinalIgnoreCase) &&
                                        string.Equals(preferences.LastPushedDatasetId, datasetId, StringComparison.OrdinalIgnoreCase) &&
                                        preferences.LastPushedDatasetVersion == datasetVersion;
                                    if (samePushed)
                                        PicoAdbSync.PushActivePlanOnly(adbPath, serial, dataset, plan, localRoot);
                                    else
                                        PicoAdbSync.PushDatasetAndPlan(adbPath, serial, dataset, plan);
                                    if (pushConfig)
                                        PicoAdbSync.PushExperimentConfig(adbPath, serial, config);
                                });
                                preferences.LastPushedDeviceSerial = serial;
                                preferences.LastPushedDatasetId = datasetId;
                                preferences.LastPushedDatasetVersion = datasetVersion;
                                preferences.Save();
                            }
                            catch (Exception ex)
                            {
                                remoteError = ex;
                            }

                            if (remoteError == null)
                            {
                                finalMessage = (pushConfig
                                    ? $"一键同步成功：材料包 {dataset.DatasetId} v{dataset.Version}、出题计划与实验参数已写入 PICO（{serial}）。"
                                    : $"一键同步成功：材料包 {dataset.DatasetId} v{dataset.Version} 与出题计划已写入 PICO（{serial}）。") + localWarning;
                                finalError = localWarning.Length > 0;
                                finalSuccess = !finalError;
                            }
                            else
                            {
                                finalMessage = (localWarning.Length > 0
                                    ? "推送 PICO 失败，且本地保存或校验未通过"
                                    : "已保存到本地，但推送 PICO 失败") + $"：{remoteError.Message}" + localWarning;
                                finalError = true;
                            }
                            if (permissionError == null)
                                permissionError = remoteError;
                        }
                    }
                }
            }
            finally
            {
                SetPushBusy(false);
                UpdateImportButton();
            }
            if (finalMessage != null)
                SetStatus(finalMessage, finalError, finalSuccess);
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
            Module.SelectedValue = config.Module ?? "";
            if (Module.SelectedValue == null) Module.SelectedIndex = 0;
            Phase.SelectedValue = config.Phase ?? "";
            if (Phase.SelectedValue == null) Phase.SelectedIndex = 0;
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
                Module = (Module.SelectedValue as string) ?? "",
                Phase = (Phase.SelectedValue as string) ?? ""
            };
        }

        private void AttachParamsChangeHandlers()
        {
            foreach (var box in new[]
            {
                FixationPointTime, Interval1Min, Interval1Max, CueTime,
                Interval2Min, Interval2Max, TargetTime, FeedbackTime,
                ReactionTimeMsMin, ReactionTimeMsMax, Series
            })
            {
                box.TextChanged += ParamsTextChanged;
            }
            Module.SelectionChanged += ParamsSelectionChanged;
            Phase.SelectionChanged += ParamsSelectionChanged;
            ExportSessionCheck.Checked += ParamsCheckChanged;
            ExportSessionCheck.Unchecked += ParamsCheckChanged;
            ParamsEnabledCheck.Checked += ParamsCheckChanged;
            ParamsEnabledCheck.Unchecked += ParamsCheckChanged;
        }

        private void ParamsTextChanged(object sender, TextChangedEventArgs args)
        {
            if (!ready) return;
            OnParamsChanged();
        }

        private void ParamsSelectionChanged(object sender, SelectionChangedEventArgs args)
        {
            if (!ready) return;
            OnParamsChanged();
        }

        private void ParamsCheckChanged(object sender, RoutedEventArgs args)
        {
            if (!ready) return;
            OnParamsChanged();
        }

        private void OnParamsChanged()
        {
            UpdateParamsEnabledVisual();
            UpdateTimeline(ReadExperimentConfig());
            ScheduleParamsAutoSave();
        }

        private void UpdateParamsEnabledVisual()
        {
            bool enabled = ParamsEnabledCheck.IsChecked == true;
            double opacity = enabled ? 1.0 : 0.52;
            TimingPanel.Opacity = opacity;
            ReactionTimePolicyGroup.Opacity = opacity;
        }

        private void ScheduleParamsAutoSave()
        {
            if (!ready) return;
            paramsSaveTimer?.Stop();
            paramsSaveTimer?.Start();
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
            paramsSaveTimer?.Stop();
            DisplayExperimentConfig(ExperimentRuntimeConfig.CreateDefaults());
            UpdateParamsEnabledVisual();
            UpdateTimeline(ReadExperimentConfig());
            ScheduleParamsAutoSave();
            SetStatus("已恢复默认参数，正在自动保存。");
        }

        private async void AutoSaveExperimentConfig()
        {
            if (!ready) return;
            var config = ReadExperimentConfig();
            if (!config.Validate(out string error))
            {
                SetStatus($"实验参数校验未通过，已保留上次有效配置：{error}", true);
                return;
            }
            if (paramsAutoSaveInFlight)
            {
                paramsAutoSaveDirty = true;
                return;
            }
            paramsAutoSaveInFlight = true;
            Exception permissionError = null;
            try
            {
                string library = DestinationPath.Text.Trim();
                await Task.Run(() => PicoAdbSync.WriteLocalExperimentConfig(library, config));
                SetStatus("实验参数已自动保存。" + config.FormatTimelineSummary(), success: true);
            }
            catch (Exception ex)
            {
                permissionError = ex;
                SetStatus($"保存本地实验参数失败：{ex.Message}", true);
            }
            finally
            {
                paramsAutoSaveInFlight = false;
            }
            PromptForPermissionIfNeeded("保存本地实验参数", permissionError);
            if (paramsAutoSaveDirty)
            {
                paramsAutoSaveDirty = false;
                ScheduleParamsAutoSave();
            }
        }

        private async void PushExperimentConfig(object sender, RoutedEventArgs args)
        {
            if (IsBusy) return;
            paramsSaveTimer?.Stop();
            var config = ReadExperimentConfig();
            if (!config.Validate(out string error))
            {
                SetStatus(error, true);
                return;
            }
            if (!string.Equals(Series.Text, config.Series, StringComparison.Ordinal))
            {
                Series.Text = config.Series;
                paramsSaveTimer?.Stop();
            }

            string adbPath = PicoAdbSync.LocateAdb(LocalInstallation.GetCustomAdbPath());
            PicoDeviceInfo device = null;
            string deviceError = null;
            if (adbPath != null)
                device = GetTargetPicoDevice(out deviceError);
            else
                deviceError = "未找到 adb.exe";

            string library = DestinationPath.Text.Trim();
            Exception permissionError = null;
            SetPushBusy(true);
            SetStatus(device != null ? $"正在保存并推送实验参数到 {device.Serial}…" : "正在保存本地实验参数…");
            string finalMessage = null;
            bool finalError = false;
            bool finalSuccess = false;
            try
            {
                Exception localError = null;
                try
                {
                    await Task.Run(() => PicoAdbSync.WriteLocalExperimentConfig(library, config));
                }
                catch (Exception ex)
                {
                    localError = ex;
                }

                Exception remoteError = null;
                if (device != null)
                {
                    string serial = device.Serial;
                    try
                    {
                        await Task.Run(() => PicoAdbSync.PushExperimentConfig(adbPath, serial, config));
                    }
                    catch (Exception ex)
                    {
                        remoteError = ex;
                    }
                }
                if (permissionError == null)
                    permissionError = remoteError ?? localError;

                string localNote = localError == null ? "" : $"；本地保存失败：{localError.Message}";
                if (device == null)
                {
                    finalMessage = (localError == null ? "实验参数已保存到本地" : "实验参数本地保存失败") +
                        $"；{deviceError}，连接 PICO 后再点一次即可同步。" + localNote;
                    finalError = true;
                }
                else if (remoteError == null)
                {
                    finalMessage = $"已保存并推送到 {device.Serial}。请重开头显实验。" + localNote;
                    finalError = localError != null;
                    finalSuccess = localError == null;
                }
                else
                {
                    finalMessage = $"推送实验参数失败：{remoteError.Message}" + localNote;
                    finalError = true;
                }
            }
            finally
            {
                SetPushBusy(false);
            }
            if (finalMessage != null)
                SetStatus(finalMessage, finalError, finalSuccess);
            PromptForPermissionIfNeeded("推送实验参数到 PICO", permissionError);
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
                SetStatus("参数修改会自动保存到本地，也可一键同步到 PICO。");
                return;
            }

            if (inExportMode)
            {
                if (!exportWorkspaceLoaded || exportMetadataLoadFailed) LoadExportWorkspaceFromDisk();
                await RefreshPicoDevicesAsync(false);
                await TryAutoPullIfNeededAsync();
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

            foreach (var session in sessions) session.PropertyChanged -= SessionPropertyChanged;
            sessions.Clear();
            var filter = activeFilter;
            int rejected = 0;
            autoAlignedSessions = false;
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
            string autoAlignSaveError = null;
            bool autoAlignSaved = true;
            if (autoAlignedSessions)
                autoAlignSaved = PersistExportMetadata(out autoAlignSaveError);
            UpdateExportSummary();
            if (exportMetadataLoadFailed)
            {
                MessageBox.Show(this, "无法读取仓库元数据，已暂停保存名单和场次绑定。请检查文件内容或占用情况后重新加载仓库。",
                    "元数据读取失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (!autoAlignSaved)
            {
                SetStatus($"已加载 {sessions.Count} 场，但自动 UID 对齐结果未能保存：{autoAlignSaveError}", true);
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
                    TryAutoAlignSessionByUid(item, parsed, protectExistingDetails: true);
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
                    bool hasManualMetadata = existingMeta != null &&
                        (!string.IsNullOrWhiteSpace(existingMeta.StudentId) ||
                         !string.IsNullOrWhiteSpace(existingMeta.Phone) ||
                         !string.IsNullOrWhiteSpace(existingMeta.Group));
                    TryAutoAlignSessionByUid(item, parsed, hasManualMetadata);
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

        private void TryAutoAlignSessionByUid(TrialSessionItem item, ParsedTrialFile parsed, bool protectExistingDetails)
        {
            if (item == null || parsed == null || roster.Count == 0) return;
            string fileUid = (parsed.FileSubjectUID ?? "").Trim();
            if (fileUid.Length == 0) return; // Never guess by order when the file has no UID.

            SubjectRecord match = null;
            int matches = 0;
            foreach (var record in roster)
            {
                if (record == null) continue;
                if (!string.Equals((record.SubjectUID ?? "").Trim(), fileUid, StringComparison.OrdinalIgnoreCase))
                    continue;
                match = record;
                matches++;
            }
            if (matches != 1 || match == null) return;

            // Never overwrite a different subject binding or manual edits.
            if (!string.IsNullOrWhiteSpace(item.SubjectUID) &&
                !string.Equals(item.SubjectUID.Trim(), fileUid, StringComparison.OrdinalIgnoreCase))
                return;
            bool hasExistingDetails = !string.IsNullOrWhiteSpace(item.StudentId) ||
                !string.IsNullOrWhiteSpace(item.Phone) ||
                !string.IsNullOrWhiteSpace(item.Group);
            if (protectExistingDetails && hasExistingDetails)
                return;

            var merged = new SubjectRecord
            {
                SubjectUID = string.IsNullOrWhiteSpace(match.SubjectUID) ? (item.SubjectUID ?? "") : match.SubjectUID,
                StudentId = string.IsNullOrWhiteSpace(match.StudentId) ? (item.StudentId ?? "") : match.StudentId,
                Phone = string.IsNullOrWhiteSpace(match.Phone) ? (item.Phone ?? "") : match.Phone,
                Group = string.IsNullOrWhiteSpace(match.Group) ? (item.Group ?? "") : match.Group
            };
            if (string.Equals(item.SubjectUID ?? "", merged.SubjectUID ?? "", StringComparison.Ordinal) &&
                string.Equals(item.StudentId ?? "", merged.StudentId ?? "", StringComparison.Ordinal) &&
                string.Equals(item.Phone ?? "", merged.Phone ?? "", StringComparison.Ordinal) &&
                string.Equals(item.Group ?? "", merged.Group ?? "", StringComparison.Ordinal))
                return;

            item.ApplySubject(merged);
            autoAlignedSessions = true;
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

        private async Task RefreshPicoDevicesAsync(bool announce)
        {
            if (IsBusy) return;
            if (usbRefreshInFlight > 0 && !announce) return;
            usbRefreshInFlight++;
            try
            {
                int revision = ++usbRefreshRevision;
                string adbPath = PicoAdbSync.LocateAdb(LocalInstallation.GetCustomAdbPath());
                if (adbPath == null)
                {
                    if (!ready) return;
                    if (revision != usbRefreshRevision) return;
                    adbMissing = true;
                    picoStatusError = "";
                    detectedDevices = new List<PicoDeviceInfo>();
                    UpdatePicoStatusUi();
                    if (announce)
                        SetStatus("未找到 adb.exe。请将 adb 放到程序同目录 adb 文件夹，或点击顶栏状态胶囊指定 ADB 路径。", true);
                    return;
                }

                try
                {
                    var devices = await Task.Run(() => PicoAdbSync.ListDevices(adbPath));
                    if (!ready) return;
                    if (revision != usbRefreshRevision) return;
                    adbMissing = false;
                    picoStatusError = "";
                    string previousSerial = (SharedDeviceCombo.SelectedItem as PicoDeviceInfo)?.Serial;
                    var presentSerials = new HashSet<string>(devices.Select(d => d.Serial), StringComparer.OrdinalIgnoreCase);
                    foreach (string serial in autoPulledDevices.Where(s => !presentSerials.Contains(s)).ToList())
                        autoPulledDevices.Remove(serial);
                    detectedDevices = devices;
                    UpdatePicoStatusUi(previousSerial);
                    if (announce)
                        SetStatus(devices.Count == 0 ? "未检测到 PICO 头显。" : $"已刷新 PICO 状态：{PicoStatusText.Text}。");
                }
                catch (Exception ex)
                {
                    if (!ready) return;
                    if (revision != usbRefreshRevision) return;
                    adbMissing = false;
                    picoStatusError = ex.Message;
                    detectedDevices = new List<PicoDeviceInfo>();
                    UpdatePicoStatusUi();
                    if (announce) SetStatus($"检测设备失败：{ex.Message}", true);
                }

                if (!ready) return;
                if (revision == usbRefreshRevision && inExportMode && !IsBusy)
                    await TryAutoPullIfNeededAsync();
            }
            finally
            {
                if (usbRefreshInFlight > 0) usbRefreshInFlight--;
            }
        }

        private void UpdatePicoStatusUi(string preferredSerial = null)
        {
            var ready = detectedDevices.Where(d => d.IsReady).ToList();
            string statusText;
            string dotColor;
            string tooltip;
            if (adbMissing)
            {
                statusText = "缺少 ADB（点此指定）";
                dotColor = "#F28374";
                tooltip = "未找到 adb.exe。点击选择 adb.exe，或将 adb 放到程序同目录 adb 文件夹。";
            }
            else if (!string.IsNullOrEmpty(picoStatusError))
            {
                statusText = "未连接 PICO";
                dotColor = "#F28374";
                tooltip = $"检测设备失败：{picoStatusError}";
            }
            else if (detectedDevices.Count == 0)
            {
                statusText = "未连接 PICO";
                dotColor = "#D4F6F2EA";
                tooltip = "未检测到 PICO 头显。请用 USB 数据线连接头显并开启 USB 调试。";
            }
            else if (ready.Count == 0)
            {
                statusText = "PICO 待允许调试";
                dotColor = "#F5C478";
                tooltip = "检测到设备但尚未授权 USB 调试，请在头显弹窗中允许调试。";
            }
            else if (detectedDevices.Count > 1)
            {
                statusText = $"已连 {detectedDevices.Count} 台设备";
                dotColor = "#F5C478";
                tooltip = "检测到多台设备，请在右侧共享设备下拉框选择目标 PICO。";
            }
            else
            {
                var device = ready[0];
                statusText = "已连接 PICO";
                dotColor = "#5FD1A2";
                tooltip = string.IsNullOrWhiteSpace(device.Model)
                    ? $"已连接 PICO：{device.Serial}"
                    : $"已连接 PICO：{device.Model}（{device.Serial}）";
            }

            PicoStatusText.Text = statusText;
            try
            {
                var color = (Color)ColorConverter.ConvertFromString(dotColor);
                PicoStatusDot.Fill = new SolidColorBrush(color);
            }
            catch (Exception) { }
            PicoStatusButton.ToolTip = tooltip;

            bool showCombo = !adbMissing && detectedDevices.Count > 1;
            SharedDeviceCombo.Visibility = showCombo ? Visibility.Visible : Visibility.Collapsed;
            suppressSharedDeviceSelection = true;
            try
            {
                if (showCombo)
                {
                    string currentSerial = preferredSerial ?? (SharedDeviceCombo.SelectedItem as PicoDeviceInfo)?.Serial;
                    SharedDeviceCombo.DisplayMemberPath = nameof(PicoDeviceInfo.DisplayText);
                    SharedDeviceCombo.ItemsSource = detectedDevices;
                    SharedDeviceCombo.SelectedItem = detectedDevices.FirstOrDefault(d =>
                            string.Equals(d.Serial, currentSerial, StringComparison.OrdinalIgnoreCase))
                        ?? ready.FirstOrDefault() ?? detectedDevices.FirstOrDefault();
                }
                else
                {
                    SharedDeviceCombo.ItemsSource = null;
                }
            }
            finally
            {
                suppressSharedDeviceSelection = false;
            }

            UpdateUsbStatusTexts();
            UpdatePullButtonEnabled();
            UpdateWirelessConfigButtonEnabled();
            UpdateHeaderResponsiveLayout(WindowContent.ActualWidth);
        }

        private void UpdateUsbStatusTexts()
        {
            var ready = detectedDevices.Where(d => d.IsReady).ToList();
            if (adbMissing)
                UsbStatusHint.Text = "未找到 adb.exe。请点击顶栏状态胶囊指定 adb.exe。";
            else if (!string.IsNullOrEmpty(picoStatusError))
                UsbStatusHint.Text = $"检测设备失败：{picoStatusError}";
            else if (detectedDevices.Count == 0)
                UsbStatusHint.Text = "插上 PICO 数据线并开启 USB 调试后会自动识别。";
            else if (ready.Count == 0)
                UsbStatusHint.Text = "检测到设备但尚未授权 USB 调试，请在头显弹窗中允许调试。";
            else if (detectedDevices.Count > 1)
                UsbStatusHint.Text = $"检测到 {detectedDevices.Count} 台设备（{ready.Count} 台已就绪），请在顶栏共享设备下拉框选择目标。";
            else
                UsbStatusHint.Text = $"已连接 {ready[0].DisplayText}，点击「立即拉取」或切到本页时自动增量拉取。";
        }

        private void UpdatePullButtonEnabled()
        {
            if (PullUsbButton == null) return;
            PullUsbButton.IsEnabled = !IsBusy && detectedDevices.Any(d => d.IsReady);
        }

        private void UpdateWirelessConfigButtonEnabled()
        {
            if (PushWirelessCfgButton == null) return;
            PushWirelessCfgButton.IsEnabled = wirelessServer.IsRunning && !IsBusy;
        }

        private PicoDeviceInfo GetTargetPicoDevice(out string error)
        {
            error = null;
            var ready = detectedDevices.Where(d => d.IsReady).ToList();
            if (detectedDevices.Count == 0)
            {
                error = "未检测到 PICO 头显";
                return null;
            }
            if (ready.Count == 0)
            {
                error = "PICO 待允许调试";
                return null;
            }
            if (ready.Count == 1)
                return ready[0];

            var selected = SharedDeviceCombo.SelectedItem as PicoDeviceInfo;
            if (selected != null && selected.IsReady &&
                ready.Any(d => string.Equals(d.Serial, selected.Serial, StringComparison.OrdinalIgnoreCase)))
                return selected;
            error = $"检测到 {ready.Count} 台已授权设备，请在顶栏共享设备下拉框中选择目标 PICO";
            return null;
        }

        private PicoDeviceInfo GetUniqueReadyPicoDevice()
        {
            var ready = detectedDevices.Where(d => d.IsReady).ToList();
            return ready.Count == 1 ? ready[0] : null;
        }

        private void SharedDeviceComboSelectionChanged(object sender, SelectionChangedEventArgs args)
        {
            if (!ready || suppressSharedDeviceSelection) return;
            var selected = SharedDeviceCombo.SelectedItem as PicoDeviceInfo;
            if (selected == null) return;
            UpdateUsbStatusTexts();
            if (inExportMode)
                SetStatus(selected.IsReady ? $"已选择目标设备：{selected.DisplayText}" : $"所选设备尚未授权：{selected.DisplayText}", !selected.IsReady);
        }

        private async void PicoStatusClick(object sender, RoutedEventArgs args)
        {
            if (adbMissing || PicoAdbSync.LocateAdb(LocalInstallation.GetCustomAdbPath()) == null)
            {
                await ChooseCustomAdbAsync();
                return;
            }
            await RefreshPicoDevicesAsync(true);
        }

        private async void ChooseCustomAdb(object sender, RoutedEventArgs args)
        {
            await ChooseCustomAdbAsync();
        }

        private async Task ChooseCustomAdbAsync()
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
                PromptForPermissionIfNeeded("保存 ADB 路径", ex);
                return;
            }
            adbMissing = PicoAdbSync.LocateAdb(LocalInstallation.GetCustomAdbPath()) == null;
            UpdatePicoStatusUi();
            await RefreshPicoDevicesAsync(false);
            if (!adbMissing) SetStatus("已指定 adb.exe，正在刷新 PICO 连接状态。");
        }

        private void SetExportBusy(bool busy)
        {
            exportBusy = busy;
            ExportWorkspaceGrid.IsEnabled = !busy;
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
            ImportFooterButtons.IsEnabled = !busy;
            ExportFooterButtons.IsEnabled = !busy;
            UpdatePullButtonEnabled();
            UpdateWirelessConfigButtonEnabled();
        }

        private async void PullFromPicoUsb(object sender, RoutedEventArgs args)
        {
            if (IsBusy) return;
            string adbPath = PicoAdbSync.LocateAdb(LocalInstallation.GetCustomAdbPath());
            if (adbPath == null)
            {
                SetStatus("未找到 adb.exe，请点击顶栏状态胶囊指定 ADB 路径。", true);
                return;
            }
            var device = GetTargetPicoDevice(out string error);
            if (device == null)
            {
                SetStatus(string.IsNullOrEmpty(error) ? "没有可用的已授权 PICO 设备。" : error + "。", true);
                return;
            }
            await PullFromPicoCoreAsync(device, false);
        }

        private async Task TryAutoPullIfNeededAsync()
        {
            if (!ready || !inExportMode || IsBusy || autoPullInProgress) return;
            var readyDevices = detectedDevices.Where(d => d.IsReady).ToList();
            if (readyDevices.Count != 1) return;
            var device = readyDevices[0];
            if (autoPulledDevices.Contains(device.Serial)) return;
            autoPullInProgress = true;
            try
            {
                await PullFromPicoCoreAsync(device, true);
            }
            finally
            {
                autoPullInProgress = false;
            }
        }

        private async Task PullFromPicoCoreAsync(PicoDeviceInfo device, bool isAuto)
        {
            if (IsBusy || device == null || !device.IsReady)
            {
                if (!IsBusy) SetStatus("没有可用的已授权 PICO 设备。", true);
                return;
            }
            string adbPath = PicoAdbSync.LocateAdb(LocalInstallation.GetCustomAdbPath());
            if (adbPath == null)
            {
                SetStatus("未找到 adb.exe，请点击顶栏状态胶囊指定 ADB 路径。", true);
                return;
            }
            autoPulledDevices.Add(device.Serial);
            SetExportBusy(true);
            SetStatus(isAuto
                ? $"检测到已连接 PICO，正在自动增量拉取 {device.DisplayText} 的实验数据…"
                : $"正在从 {device.DisplayText} 增量拉取实验数据…");
            Exception permissionError = null;
            try
            {
                string directory = RawCsvDir;
                string serial = device.Serial;
                var report = await Task.Run(() => PicoAdbSync.PullIncremental(adbPath, serial, directory));
                var filter = activeFilter;
                int rejected = 0;
                autoAlignedSessions = false;
                foreach (string f in report.AddedFiles)
                    if (TryAddOrRefreshSession(f, "USB", "新增", filter) == null) rejected++;
                foreach (string f in report.UpdatedFiles)
                    if (TryAddOrRefreshSession(f, "USB", "已更新", filter) == null) rejected++;

                bool metadataSaved = PersistExportMetadata(out string persistError);
                UpdateExportSummary();
                string prefix = isAuto ? "已自动拉取 PICO 数据：" : "USB 拉取完成：";

                if (rejected > 0)
                {
                    string warning = $"{prefix}共拉取 {report.AddedFiles.Count + report.UpdatedFiles.Count} 份，{rejected} 份无法解析，未纳入本次刷新。";
                    if (!metadataSaved) warning += $" 已在当前窗口应用，但保存到仓库失败：{persistError}";
                    SetStatus(warning, true);
                }
                else if (!string.IsNullOrWhiteSpace(report.ErrorMessage))
                {
                    SetStatus(metadataSaved
                        ? $"{(isAuto ? "已自动拉取：" : "")}{report.ErrorMessage}"
                        : $"{(isAuto ? "已自动拉取：" : "")}{report.ErrorMessage} 已在当前窗口应用，但保存到仓库失败：{persistError}", true);
                }
                else if (!metadataSaved)
                {
                    SetMetadataPersistFailure(persistError);
                }
                else
                {
                    SetStatus($"{prefix}新增 {report.AddedFiles.Count} 份、更新 {report.UpdatedFiles.Count} 份、跳过未变更 {report.SkippedUnchanged} 份。", success: true);
                }
            }
            catch (Exception ex)
            {
                permissionError = ex;
                SetStatus(isAuto ? $"自动拉取 PICO 数据失败：{ex.Message}" : $"USB 拉取失败：{ex.Message}", true);
            }
            finally
            {
                SetExportBusy(false);
                UpdatePullButtonEnabled();
            }
            PromptForPermissionIfNeeded(isAuto ? "自动拉取 PICO 数据" : "从 PICO 拉取数据", permissionError);
        }

        private void OnNetworkAddressChanged(object sender, EventArgs args)
        {
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!ready || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
                RefreshWirelessAddresses(true);
                UpdateWirelessEndpointDisplay();
                if (inExportMode && !IsBusy)
                    SetStatus("检测到网络变化，已刷新本机局域网地址。");
            }));
        }

        private void WirelessIpChanged(object sender, SelectionChangedEventArgs args)
        {
            if (!ready || suppressWirelessIpSelection) return;
            var option = WirelessIpCombo.SelectedItem as LanAddressOption;
            if (option != null && !string.IsNullOrWhiteSpace(option.Address) && preferences != null)
            {
                preferences.LastWirelessIp = option.Address;
                preferences.Save();
            }
            UpdateWirelessEndpointDisplay();
        }

        private string RefreshWirelessAddresses(bool preferRecommended = false)
        {
            string previousAddress = (WirelessIpCombo.SelectedItem as LanAddressOption)?.Address;
            if (string.IsNullOrWhiteSpace(previousAddress) && preferences != null)
                previousAddress = preferences.LastWirelessIp;
            var options = WirelessReceiverServer.GetLocalLanAddressOptions()
                .Where(o => !string.Equals(o.Address, "127.0.0.1", StringComparison.Ordinal))
                .ToList();
            suppressWirelessIpSelection = true;
            try
            {
                WirelessIpCombo.ItemsSource = options;
                LanAddressOption selected = null;
                if (!preferRecommended && !string.IsNullOrEmpty(previousAddress))
                {
                    selected = options.FirstOrDefault(o =>
                        string.Equals(o.Address, previousAddress, StringComparison.OrdinalIgnoreCase));
                }
                if (selected == null)
                    selected = options.FirstOrDefault(o => o.IsRecommended) ?? options.FirstOrDefault();
                WirelessIpCombo.SelectedItem = selected;
            }
            finally
            {
                suppressWirelessIpSelection = false;
            }
            return (WirelessIpCombo.SelectedItem as LanAddressOption)?.Address;
        }

        private static string FormatWirelessEndpointDisplay(string url, LanAddressOption option)
        {
            if (option == null || string.IsNullOrWhiteSpace(option.InterfaceName)) return url;
            return $"{url}（{option.InterfaceName}）";
        }

        private void UpdateWirelessEndpointDisplay()
        {
            if (!wirelessServer.IsRunning)
            {
                WirelessEndpointBox.Text = "未开启无线接收";
                return;
            }
            var option = WirelessIpCombo.SelectedItem as LanAddressOption;
            if (option == null || string.IsNullOrWhiteSpace(option.Address))
            {
                WirelessEndpointBox.Text = "未检测到局域网 IPv4 地址";
                return;
            }
            WirelessEndpointBox.Text = FormatWirelessEndpointDisplay(
                $"http://{option.Address}:{wirelessServer.ListeningPort}", option);
        }

        private void SaveWirelessPreferences()
        {
            if (preferences == null) return;
            preferences.RequirePairCode = RequirePairCodeCheck.IsChecked == true;
            string code = PairCodeBox.Text.Trim();
            if (code.Length > 0 && code.Length <= 8 && code.All(c => c >= '0' && c <= '9'))
                preferences.PairCode = code;
            var option = WirelessIpCombo.SelectedItem as LanAddressOption;
            if (option != null && !string.IsNullOrWhiteSpace(option.Address))
                preferences.LastWirelessIp = option.Address;
            preferences.Save();
        }

        private bool EnsureWirelessReceiverRunning(out string error)
        {
            error = null;
            string code = PairCodeBox.Text.Trim();
            bool requireCode = RequirePairCodeCheck.IsChecked == true;
            if (requireCode && (string.IsNullOrWhiteSpace(code) || code.Length > 8 || code.Any(c => c < '0' || c > '9')))
            {
                error = "启用配对码校验时，请输入 1 至 8 位数字配对码。";
                return false;
            }
            try
            {
                wirelessServer.ConfigurePairing(requireCode, code);
                if (!wirelessServer.IsRunning)
                {
                    Directory.CreateDirectory(RawCsvDir);
                    wirelessServer.Start(RawCsvDir, requireCode, code);
                }
                else
                {
                    wirelessServer.UpdateDirectory(RawCsvDir);
                }
                UpdateReceiverButton();
                RefreshWirelessAddresses();
                UpdateWirelessEndpointDisplay();
                WirelessStatusHint.Text = requireCode
                    ? $"已开启接收（配对码：{code}）。头显同 Wi-Fi 下自动发现或按配置推送。"
                    : "已开启局域网免密直连。请注意避免多人实验串台。";
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private async Task PushWirelessConfigToDeviceAsync(string adbPath, PicoDeviceInfo device, string ip, bool isAutoOnEnable)
        {
            bool requireCode = RequirePairCodeCheck.IsChecked == true;
            string code = requireCode ? PairCodeBox.Text.Trim() : "";
            var option = WirelessIpCombo.SelectedItem as LanAddressOption;
            if (option == null || !string.Equals(option.Address, ip, StringComparison.OrdinalIgnoreCase))
            {
                option = WirelessReceiverServer.GetLocalLanAddressOptions()
                    .FirstOrDefault(o => string.Equals(o.Address, ip, StringComparison.OrdinalIgnoreCase));
            }
            string url = $"http://{ip}:{wirelessServer.ListeningPort}";
            string displayUrl = FormatWirelessEndpointDisplay(url, option);
            Exception permissionError = null;
            try
            {
                wirelessServer.ConfigurePairing(requireCode, code);
                SetExportBusy(true);
                SetStatus(isAutoOnEnable ? "无线接收已开启，正在自动写入 PICO…" : "正在通过 USB 写入无线接收配置…");
                WirelessEndpointBox.Text = $"正在写入  {displayUrl}";
                string serial = device.Serial;
                await Task.Run(() => PicoAdbSync.PushWirelessConfig(adbPath, serial, url, code));
                WirelessEndpointBox.Text = $"已写入  {displayUrl}";
                if (preferences != null)
                {
                    preferences.LastWirelessIp = ip;
                    SaveWirelessPreferences();
                }
                SetStatus(isAutoOnEnable
                    ? "无线接收已开启并已自动写入 PICO（重开头显游戏生效）"
                    : $"已将无线接收配置写入 PICO（{url}）。拔下数据线后，同局域网即可自动推送数据。", success: true);
            }
            catch (Exception ex)
            {
                permissionError = ex;
                WirelessEndpointBox.Text = $"写入失败  {displayUrl}";
                SetStatus(isAutoOnEnable
                    ? $"无线接收已开启，但自动写入 PICO 失败：{ex.Message}；可点「写入无线配置到 PICO」重试。"
                    : $"写入无线配置失败：{ex.Message}", true);
            }
            finally
            {
                SetExportBusy(false);
            }
            PromptForPermissionIfNeeded("写入无线配置到 PICO", permissionError);
        }

        private async void PushWirelessConfigToPico(object sender, RoutedEventArgs args)
        {
            if (IsBusy) return;
            bool wasRunning = wirelessServer.IsRunning;
            if (!EnsureWirelessReceiverRunning(out string ensureError))
            {
                SetStatus($"无法准备无线接收服务：{ensureError}", true);
                return;
            }
            if (!wasRunning && preferences != null)
            {
                preferences.WirelessAutoStart = true;
                SaveWirelessPreferences();
            }
            string adbPath = PicoAdbSync.LocateAdb(LocalInstallation.GetCustomAdbPath());
            if (adbPath == null)
            {
                SetStatus("未找到 adb.exe，请点击顶栏状态胶囊指定 ADB 路径。", true);
                return;
            }
            var device = GetTargetPicoDevice(out string deviceError);
            if (device == null)
            {
                SetStatus(string.IsNullOrEmpty(deviceError)
                    ? "请先通过 USB 连接并授权 PICO，再写入无线配置。"
                    : deviceError + "。", true);
                return;
            }
            string ip = (WirelessIpCombo.SelectedItem as LanAddressOption)?.Address;
            if (string.IsNullOrWhiteSpace(ip))
            {
                RefreshWirelessAddresses();
                ip = (WirelessIpCombo.SelectedItem as LanAddressOption)?.Address;
            }
            if (string.IsNullOrWhiteSpace(ip))
            {
                SetStatus("未检测到可供头显访问的局域网 IPv4 地址。", true);
                return;
            }
            await PushWirelessConfigToDeviceAsync(adbPath, device, ip, false);
        }

        private void UpdateReceiverButton()
        {
            bool running = wirelessServer.IsRunning;
            WirelessToggleButton.Content = running ? "停止无线接收" : "开启无线接收";
            WirelessToggleButton.Tag = running ? "Running" : null;
            UpdateWirelessConfigButtonEnabled();
        }

        private async void ToggleWirelessReceiver(object sender, RoutedEventArgs args)
        {
            if (wirelessServer.IsRunning)
            {
                wirelessServer.Stop();
                if (preferences != null)
                {
                    preferences.WirelessAutoStart = false;
                    SaveWirelessPreferences();
                }
                UpdateReceiverButton();
                WirelessEndpointBox.Text = "未开启无线接收";
                WirelessStatusHint.Text = "无线接收已停止。";
                UpdateBusyFeedback();
                SetStatus("局域网无线接收已关闭。");
                return;
            }

            if (IsBusy) return;
            if (!EnsureWirelessReceiverRunning(out string ensureError))
            {
                SetStatus($"无法启动无线接收：{ensureError}", true);
                return;
            }
            if (preferences != null)
            {
                preferences.WirelessAutoStart = true;
                SaveWirelessPreferences();
            }
            UpdateReceiverButton();
            UpdateBusyFeedback();

            var device = GetUniqueReadyPicoDevice();
            if (device == null)
            {
                SetStatus($"局域网无线接收已开启，监听端口 {wirelessServer.ListeningPort}。连接 PICO 后可点「写入无线配置到 PICO」。", success: true);
                return;
            }
            string adbPath = PicoAdbSync.LocateAdb(LocalInstallation.GetCustomAdbPath());
            string ip = (WirelessIpCombo.SelectedItem as LanAddressOption)?.Address;
            if (adbPath == null || string.IsNullOrWhiteSpace(ip))
            {
                SetStatus("无线接收已开启，但未找到 ADB 或局域网 IP，未能自动写入 PICO；可使用「写入无线配置到 PICO」重试。", true);
                return;
            }
            await PushWirelessConfigToDeviceAsync(adbPath, device, ip, true);
        }

        private void WirelessOptionChanged(object sender, RoutedEventArgs args)
        {
            if (!ready) return;
            bool required = RequirePairCodeCheck.IsChecked == true;
            string code = PairCodeBox.Text.Trim();
            try
            {
                wirelessServer.ConfigurePairing(required, code);
                if (wirelessServer.IsRunning)
                    WirelessStatusHint.Text = required ? "已启用配对码校验。" : "已开启局域网免密直连。";
                SaveWirelessPreferences();
            }
            catch (ArgumentException ex)
            {
                // Stop immediately so clearing a code cannot enable anonymous uploads.
                if (wirelessServer.IsRunning)
                {
                    wirelessServer.Stop();
                    UpdateReceiverButton();
                    WirelessEndpointBox.Text = "未开启无线接收";
                    if (preferences != null)
                    {
                        preferences.WirelessAutoStart = false;
                        preferences.Save();
                    }
                    UpdateBusyFeedback();
                }
                WirelessStatusHint.Text = ex.Message;
            }
        }

        private void RegeneratePairCode(object sender, RoutedEventArgs args)
        {
            PairCodeBox.Text = WirelessReceiverServer.GenerateRandomPairCode();
        }

        private async Task RunInitialAutoFeaturesAsync()
        {
            if (initializedAutoFeatures) return;
            initializedAutoFeatures = true;
            if (preferences.WirelessAutoStart)
            {
                if (!exportWorkspaceLoaded || exportMetadataLoadFailed)
                    LoadExportWorkspaceFromDisk();
                if (!wirelessServer.IsRunning)
                {
                    if (EnsureWirelessReceiverRunning(out string error))
                    {
                        UpdateReceiverButton();
                        UpdateBusyFeedback();
                        SetStatus($"无线接收已自动就绪（监听端口 {wirelessServer.ListeningPort}）。", success: true);
                    }
                    else
                    {
                        preferences.WirelessAutoStart = false;
                        preferences.Save();
                        SetStatus($"无线接收自动启动失败：{error}", true);
                    }
                }
            }
            await RefreshPicoDevicesAsync(false);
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
            bool useRecord = UseRecordThresholdCheck.IsChecked == true;
            double? minRt = TrialCsvReader.ParseDouble(MinRtBox.Text);
            double? maxRt = TrialCsvReader.ParseDouble(MaxRtBox.Text);
            bool valid = minRt.HasValue && maxRt.HasValue;
            if (valid)
            {
                try { TrialCsvReader.ValidateThresholds(minRt.Value, maxRt.Value); }
                catch (ArgumentException) { valid = false; }
            }
            if (!valid)
            {
                if (!useRecord)
                {
                    if (!minRt.HasValue || !maxRt.HasValue)
                        SetStatus("RT 下限和上限必须填写有限的非负数（毫秒）。", true);
                    else
                    {
                        try { TrialCsvReader.ValidateThresholds(minRt.Value, maxRt.Value); }
                        catch (ArgumentException ex) { SetStatus(ex.Message, true); }
                    }
                    return false;
                }
                var fallback = activeFilter ?? new TrialFilterSettings();
                minRt = fallback.CustomMinRtMs;
                maxRt = fallback.CustomMaxRtMs;
                try { TrialCsvReader.ValidateThresholds(minRt.Value, maxRt.Value); }
                catch (ArgumentException)
                {
                    minRt = 100;
                    maxRt = 3000;
                }
            }
            filter = new TrialFilterSettings
            {
                UseRecordThresholds = useRecord,
                CustomMinRtMs = minRt.Value,
                CustomMaxRtMs = maxRt.Value,
                ExcludeTimeout = ExcludeTimeoutCheck.IsChecked == true,
                EnforceTargetLimit = EnforceTargetLimitCheck.IsChecked == true
            };
            return true;
        }

        private void UpdateFilterInputState()
        {
            bool useRecord = UseRecordThresholdCheck.IsChecked == true;
            MinRtBox.IsEnabled = !useRecord;
            MaxRtBox.IsEnabled = !useRecord;
            double opacity = useRecord ? 0.52 : 1.0;
            MinRtBox.Opacity = opacity;
            MaxRtBox.Opacity = opacity;
        }

        private void FilterOptionChanged(object sender, RoutedEventArgs args)
        {
            if (!ready || suppressFilterEvents) return;
            UpdateFilterInputState();
            ScheduleFilterRecalc();
        }

        private void FilterTextChanged(object sender, TextChangedEventArgs args)
        {
            if (!ready || suppressFilterEvents) return;
            ScheduleFilterRecalc();
        }

        private void ScheduleFilterRecalc()
        {
            if (!ready) return;
            filterSaveTimer?.Stop();
            filterSaveTimer?.Start();
        }

        private void SaveFilterPreferences(TrialFilterSettings filter)
        {
            if (preferences == null || filter == null) return;
            preferences.UseRecordThresholds = filter.UseRecordThresholds;
            preferences.CustomMinRtMs = filter.CustomMinRtMs;
            preferences.CustomMaxRtMs = filter.CustomMaxRtMs;
            preferences.ExcludeTimeout = filter.ExcludeTimeout;
            preferences.EnforceTargetLimit = filter.EnforceTargetLimit;
            preferences.Save();
        }

        private bool ApplyFilterFromControls(bool showStatus)
        {
            if (!TryReadFilter(out var filter)) return false;
            activeFilter = filter;
            SaveFilterPreferences(filter);
            foreach (var s in sessions)
                s.Recalculate(filter);
            RefreshTrialDetailPreview();
            UpdateExportSummary();
            if (showStatus && inExportMode)
                SetStatus($"已按当前 RT 规则自动重算 {sessions.Count} 场统计：{filter.DescribeRule()}。", success: true);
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
                if (!PersistExportMetadata(out string persistError))
                    SetMetadataPersistFailure(persistError);
                else
                    SetStatus($"已导入 {roster.Count} 位被试名单，收到新场次会自动按 UID 对齐，也可点「按顺序批量对齐」。", success: true);
            }
            catch (Exception ex)
            {
                SetStatus($"导入被试名单失败：{ex.Message}", true);
            }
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

        private void ToggleSelectAllSessions(object sender, RoutedEventArgs args)
        {
            bool allSelected = sessions.Count > 0 && sessions.All(s => s.IsSelected);
            SetAllSelections(!allSelected);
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
            bool allSelected = sessions.Count > 0 && sessions.All(s => s.IsSelected);
            ToggleSelectAllButton.Content = allSelected ? "全不选" : "全选";
            ToggleSelectAllButton.IsEnabled = sessions.Count > 0;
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
            devicePollTimer?.Stop();
            FlushPendingDebouncedSaves();
            if (!PersistExportMetadata(out string persistError))
                SetStatus($"关闭前保存仓库元数据失败：{persistError}", true);
            if (networkAddressSubscribed)
            {
                NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
                networkAddressSubscribed = false;
            }
            if (glass != null)
            {
                glass.LayoutChanged -= ScheduleWindowLayoutUpdate;
                glass.GlassChanged -= ApplyBackdrop;
                glass.DeviceChanged -= OnUsbDevicesChanged;
                glass.Dispose();
                glass = null;
            }
            wirelessServer.FileReceived -= OnWirelessFileReceived;
            wirelessServer.LogMessage -= OnWirelessLogMessage;
            wirelessServer.Dispose();
            ready = false;
            base.OnClosing(args);
        }

        private void FlushPendingDebouncedSaves()
        {
            bool planPending = planSaveTimer?.IsEnabled == true;
            bool paramsPending = paramsSaveTimer?.IsEnabled == true;
            bool filterPending = filterSaveTimer?.IsEnabled == true;
            planSaveTimer?.Stop();
            paramsSaveTimer?.Stop();
            filterSaveTimer?.Stop();
            if (planPending)
                AutoSavePlanNow(true);
            if (paramsPending)
                SavePendingParamsSynchronously();
            if (filterPending && TryReadFilter(out var filter))
                SaveFilterPreferences(filter);
        }

        private void SavePendingParamsSynchronously()
        {
            var config = ReadExperimentConfig();
            if (!config.Validate(out _)) return;
            try
            {
                PicoAdbSync.WriteLocalExperimentConfig(DestinationPath.Text.Trim(), config);
            }
            catch (Exception ex)
            {
                SetStatus($"关闭前保存实验参数失败：{ex.Message}", true);
            }
        }

        private static string NormalizePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try { return Path.GetFullPath(path.Trim()); }
            catch { return path.Trim(); }
        }

        private static CsvSourceSignature CaptureCsvSourceSignature(string csvPath, string imageRootPath)
        {
            string normalizedCsv = NormalizePath(csvPath);
            if (string.IsNullOrWhiteSpace(normalizedCsv)) return null;
            DateTime lastWriteTimeUtc = DateTime.MinValue;
            long length = -1;
            try
            {
                var info = new FileInfo(normalizedCsv);
                if (info.Exists)
                {
                    lastWriteTimeUtc = info.LastWriteTimeUtc;
                    length = info.Length;
                }
            }
            catch (Exception)
            {
                // Treat unreadable/missing files as an unmatched signature so the caller re-imports.
            }
            return new CsvSourceSignature
            {
                CsvPath = normalizedCsv,
                LastWriteTimeUtc = lastWriteTimeUtc,
                Length = length,
                ImageRootPath = NormalizePath(imageRootPath)
            };
        }

        private static bool SameSourceSignature(CsvSourceSignature a, CsvSourceSignature b)
        {
            if (a == null || b == null) return false;
            return string.Equals(a.CsvPath, b.CsvPath, StringComparison.OrdinalIgnoreCase) &&
                a.LastWriteTimeUtc == b.LastWriteTimeUtc &&
                a.Length == b.Length &&
                string.Equals(a.ImageRootPath, b.ImageRootPath, StringComparison.OrdinalIgnoreCase);
        }

        private void SetStatus(string text, bool error = false, bool success = false)
        {
            Status.Text = text;
            Status.ToolTip = text;
            Status.SetResourceReference(TextBlock.ForegroundProperty, error ? "StatusErrorBrush" : success ? "StatusSuccessBrush" : "PaperBrush");
            StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, error ? "ErrorDotBrush" : success ? "SuccessDotBrush" : "StatusDotBrush");
            StatusHalo.SetResourceReference(Border.BackgroundProperty, error ? "ErrorHaloBrush" : success ? "SuccessGlassBrush" : "StatusHaloBrush");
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

        private sealed class CsvSourceSignature
        {
            public string CsvPath { get; set; } = "";
            public DateTime LastWriteTimeUtc { get; set; }
            public long Length { get; set; }
            public string ImageRootPath { get; set; } = "";
        }
    }
}
