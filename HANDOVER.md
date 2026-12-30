# ABias_Environment (PicoGame) 项目交接文档

> **交接日期**：2026-12-30  
> **适用对象**：后续开发队友、实验操作员 / 指导老师  
> **核心平台**：Unreal Engine 5.6 + PICO OpenXR（PICO Neo 3，Android ARM64） + Windows 桌面管理工具（.NET Framework 4.8 WPF）

---

## 一、当前整体进度总览

目前已跑通 **「准备刺激材料与控制表 → 桌面工具一键推送到 PICO → 头显按随机/顺序洗牌运行实验 → USB / 局域网无线实时回传数据 → 电脑端对齐被试信息与可调 RT 筛选 → 导出 4 表科研 Excel」** 的完整闭环，并在 **PICO Neo 3 真机**上验证通过。

### 已验证通过的功能
- **PICO 真机启动与退出稳定性**：已定位并根治 PICO Neo 3（Android 10 / `vulkan.kona.so`）退出后二次启动闪退问题（[Config/Android/AndroidEngine.ini](Config/Android/AndroidEngine.ini)），实机验证「打开 → 左手 ≡ 菜单键退出 → 再打开」正常。
- **PICO 真机办公室墙面渲染**：已修复 [Content/OfficeRebuild/Materials/](Content/OfficeRebuild/Materials) 全部 7 个母材质缺失 `bUsedWithStaticLighting` 标记导致真机回退默认材质的问题，并已重 Cook 打包安装。
- **外部材料包与规范随机洗牌**：真机实测通过 `ControlList/前后测/正式/pre_formal.csv`（中文子路径刺激图 + 分轮无放回洗牌 + `active_plan.json` 外部热切换），换图与换随机规则**无需重新打包 APK**。
- **双通道数据导出（USB + 局域网无线）**：
  - USB 增量拉取实机通过；
  - 手机热点局域网无线实时回传实机通过；
  - 导出 CSV 已包含双时间戳（`TargetOnsetUTC` / `ResponseUTC`）、真实图片路径、`靶点同侧/异侧(1/0)`、控制表 D–I 原始透传列、`ControlCsvLine` / `OrderMode` / `RandomSeed` 溯源列；
  - 桌面工具支持 UTF-8/GBK 被试名单导入对齐、可调 RT 有效阈值、单场独立 4 表 Excel 及多场一键合并总表。

---

## 二、实验员快速操作手册（开箱即用）

### 1. 工具位置与分发给其他电脑
- **本机直接运行**：`Tools/ABiasMaterials/Release/ABiasMaterials.exe`
- **发给其他未装 Python / Android SDK 的 Windows 电脑**：运行 `Tools/ABiasMaterials/PackageRelease.bat` 生成 `Tools/ABiasMaterials/PortableDist/`（内含 `ABiasMaterials.exe` + 最小 `adb` 三件套），将整个 `PortableDist` 文件夹拷给对方双击即可使用（如需开始菜单快捷方式，点窗口右上角「安装到电脑」）。

### 2. 换刺激图 / 切换随机或顺序出题（免重打包 APK）
1. 刺激图与试次控制表统一放在仓库根目录 `ControlList/`（目录说明见 [ControlList/README.md](ControlList/README.md)）：
   - `ControlList/前后测/练习/`：`pre_practice.csv`、`post_practice.csv`
   - `ControlList/前后测/正式/`：`pre_formal.csv`、`post_formal.csv`（含 7 类情绪 140 张无损小写 `.png`）
   - `ControlList/被试名单模板.csv`：被试信息表模板（`被试编号,学号,电话号码,组别`）
2. 打开 `ABiasMaterials.exe`（默认在「材料导入」页）：
   - 点「选 CSV…」选中 `ControlList/` 下的目标控制表（图片根目录会自动识别并填入 `ControlList`）；
   - 点 **「检查并导入」** 生成带版本号的材料包。
3. 在左侧下方 **「实机出题顺序与推送到 PICO」** 区：
   - 选择刚导入的点探测材料包；
   - 设置 **随机读取（分轮无放回洗牌）** 或 **顺序读取**、循环开关与循环次数、防跨轮连号、随机种子（`0` 表示每次自动随机，非 `0` 可复现顺序）；
   - 连接唯一一台 PICO 头显，点 **「一键推送材料包与配置到 PICO（USB）」** 即可生效。

### 3. 在 PICO 头显上运行与退出实验
- 应用名：**ABias实验**（包名：`com.abias.picogame`）。
- **暂停 / 退出游戏**：按 **左手柄的菜单键（≡ 三条杠）** 呼出 3D 暂停面板，手枪激光瞄准「继续 / 再来一次 / 退出游戏」，扣右手扳机松开确认。

### 4. 从 PICO 导出数据到电脑（USB 或局域网无线）
打开 `ABiasMaterials.exe` → 点击右上角 **「数据导出」**：

- **方式 A：USB 增量拉取（最稳）**
  - 插上数据线 → 点左侧「2. USB 有线拉取」旁的「刷新」→ 点 **「从 PICO 增量拉取数据（USB）」**（自动跳过未变更旧文件）。
- **方式 B：局域网无线实时回传（免插线）**
  1. 确保电脑和 PICO 连同一个路由器 Wi-Fi、手机热点或 Windows 移动热点（避开带设备隔离的校园公共 Wi-Fi）。
  2. 在左侧「3. 局域网无线接收」点击 IP 下拉框旁的「刷新」，选排在最前面带 **「推荐」** 标注的真实网卡 IP（自动过滤 Mihomo 代理、VPN、WSL 等虚拟网卡）。
  3. 点 **「开启无线接收」**（默认开启 4 位配对码保护学号/手机号）。
  4. 趁 USB 线连着点一次 **「通过 USB 写入无线配置到 PICO」**（写入 `wireless.json` 后拔线，重开一次头显游戏即可自动实时回传；断网时本地照常写 CSV 不丢数据）。
- **被试信息对齐与 Excel 导出**
  1. 点「导入被试名单 CSV…」导入包含 `被试编号/UID`、`学号`、`电话号码`、`组别` 的名单表（兼容 UTF-8 与 Excel GBK），可下拉单场绑定、按时间顺序批量对齐，或双击表格单元格手改 `模块（前测/训练/后测）` 与 `阶段（练习/正式）`。
  2. 左侧「4. 有效反应时（RT）筛选规则」默认沿用游戏蓝图变量 `MinRT_ms` / `MaxRT_ms` / `TargetLimit_ms`，也可随时切换自定义区间一键重算。
  3. 点底部 **「导出选中（单场独立 Excel）」** 或 **「合并选中为总 Excel 表」**，每份 `.xlsx` 自动生成 4 张工作表：
     - `有效实验数据`（已按当前 RT 规则剔除超时与异常，可直接进 SPSS/R）
     - `全部原始数据`（保留头显原值 `OriginalValidRT` 与桌面独立筛选列 `DesktopValidRT` / 剔除原因 / 实际阈值）
     - `场次汇总统计`（总试次、有效试次、剔除率、有效 ACC%、有效平均 RT）
     - `数据来源说明`（全字段中文词典）

---

## 三、开发架构与核心文件地图

### 1. UE 5.6 插件与配置（均保持 `BP_TrialManager.uasset` 零连线改动）

| 模块 / 文件 | 职责与关键实现 |
| :--- | :--- |
| [Plugins/VRExpansionPlugin-5.6-Locked/.../ABiasDatasetCsv.cpp](Plugins/VRExpansionPlugin-5.6-Locked/VRExpansionPlugin/Source/VRExpansionPlugin/Private/ABiasDatasetCsv.cpp) | 解析点探测（前 9 列固定 + 允许第 10+ 扩展列）和视觉搜索（前 8 列固定 + 允许扩展列）CSV；校验点探测第 3 列为 `左/右/Left/Right`；拦截 43 个导出保留列名冲突。 |
| [Plugins/VRExpansionPlugin-5.6-Locked/.../ABiasDatasetLibrary.h/.cpp](Plugins/VRExpansionPlugin-5.6-Locked/VRExpansionPlugin/Source/VRExpansionPlugin/Public/ABiasDatasetLibrary.h) | 解码外部 PNG/JPEG 为 `UTexture2D` 并挂载 `UABiasImageSourceUserData` 保留真实图片相对路径；Android 下 `GetDatasetRoot()` 优先通过 JNI 返回 `/sdcard/Android/data/com.abias.picogame/files/ABiasDatasets`。 |
| [Plugins/VRExpansionPlugin-5.6-Locked/.../ABiasDotProbeDataset.h/.cpp](Plugins/VRExpansionPlugin-5.6-Locked/VRExpansionPlugin/Source/VRExpansionPlugin/Public/ABiasDotProbeDataset.h) | 优先读取 `ABiasDatasets/active_plan.json`（无则回退 `Config/DefaultGame.ini`）；实现整行绑定 + Fisher-Yates 分轮无放回洗牌 + 防跨轮连号 + 循环控制 + 种子复现；通过 `UPROPERTY(Transient)` 暴露当前试次控制表 D–J 列、同侧/异侧判定及溯源字段供 `TrialExport` 零耦合反射读取。 |
| [Plugins/TrialExport/Source/TrialExport/ProbeTimingLibrary.h/.cpp](Plugins/TrialExport/Source/TrialExport/ProbeTimingLibrary.h) | 视线检测到躯干 `spine_03` 首次可见时锁存精确 `TargetOnsetUTC`，仅在写盘成功后清除。 |
| [Plugins/TrialExport/Source/TrialExport/TrialExportLibrary.h/.cpp](Plugins/TrialExport/Source/TrialExport/TrialExportLibrary.h) | 逐试次落盘 CSV（保留 `AppendDotProbeTrial` 原签名不变）；自动写入双时间戳、真实图片路径、控制表 D–J 列、同侧/异侧（1/0）、溯源列，并预留 `SetSubjectInfo`、`SetExperimentStage`、`SetNextTrialEyeData`、`AppendVisualSearchTrial` 等蓝图节点。 |
| [Plugins/TrialExport/Source/TrialExport/TrialWirelessSync.h/.cpp](Plugins/TrialExport/Source/TrialExport/TrialWirelessSync.h) | 默认关闭，读取有效 `wireless.json` 后启用；后台线程读盘 + 按文件串行 HTTP POST 上传防乱序覆盖；模块退出时安全取消请求。 |
| [Plugins/TrialExport/TrialExport_UPL.xml](Plugins/TrialExport/TrialExport_UPL.xml) | 向 AndroidManifest 注入 `INTERNET`、`ACCESS_NETWORK_STATE` 与 `android:usesCleartextTraffic="true"`（TargetSDK 34 放行局域网明文 HTTP）。 |
| [Plugins/TrialPause/Source/TrialPause/TrialPauseSubsystem.cpp](Plugins/TrialPause/Source/TrialPause/TrialPauseSubsystem.cpp) | 左手 ≡ 菜单键呼出暂停菜单（继续 / 再来一次 / 退出游戏），支持暂停时补偿实验计时时间戳。 |
| [Config/Android/AndroidEngine.ini](Config/Android/AndroidEngine.ini) | Android 专用配置：设置 `r.Vulkan.PipelineCacheLoad=0` 与 `r.Vulkan.UseChunkedPSOCache=0`，根治 PICO Neo 3 二次启动 Vulkan PSO 缓存闪退。 |

### 2. Windows 桌面工具（`Tools/ABiasMaterials/`，纯 .NET Framework 4.8 WPF，零第三方依赖）

| 文件 | 职责 |
| :--- | :--- |
| [MainWindow.xaml](Tools/ABiasMaterials/MainWindow.xaml) / [MainWindow.xaml.cs](Tools/ABiasMaterials/MainWindow.xaml.cs) | 主界面，顶栏右上角按钮在「材料导入 + 推送 PICO」与「PICO 数据导出工作台」间无缝切换。 |
| [CsvTable.cs](Tools/ABiasMaterials/CsvTable.cs) / [MaterialImporter.cs](Tools/ABiasMaterials/MaterialImporter.cs) | 实验材料包 CSV 与图片校验导入（与 UE 端共用同一套扩展列与保留字段校验规则）。 |
| [PicoAdbSync.cs](Tools/ABiasMaterials/PicoAdbSync.cs) | 免 SDK 自动查找 `adb.exe`、设备检测与包名核验、USB 增量拉取 CSV、临时目录原子切换推送材料包与 `active_plan.json`、推送 `wireless.json`。 |
| [WirelessReceiverServer.cs](Tools/ABiasMaterials/WirelessReceiverServer.cs) | 基于 `TcpListener` 的免管理员权限 HTTP 接收服务（默认端口 `18765`，UDP 发现 `18766`）；8 并发限流、15s 超时、配对码校验、拒绝较短旧快照覆盖（`409 Conflict`）、中文网卡标注与推荐排序。 |
| [TrialCsvReader.cs](Tools/ABiasMaterials/TrialCsvReader.cs) / [TrialExportModels.cs](Tools/ABiasMaterials/TrialExportModels.cs) / [SubjectRosterService.cs](Tools/ABiasMaterials/SubjectRosterService.cs) | 严格 CSV 解析（兼容旧 19/20 列与新版 30+ 列及 4 图搜索）、可调 RT 筛选、被试名单导入与 `abias_export_metadata.json` 安全持久化（自定义 ADB 路径隔离存在 `%LocalAppData%\ABiasMaterials\adb_path.txt`）。 |
| [TrialXlsxWriter.cs](Tools/ABiasMaterials/TrialXlsxWriter.cs) | 纯原生 OpenXML 生成 4 工作表 `.xlsx`（支持超 26 列 `AA`/`AB`、Unicode 代理对、单场独立导出与异构多场合并总表）。 |

---

## 四、两端文件与协议契约（切勿随意改名）

1. **PICO 存储路径（包名 `com.abias.picogame`）**
   - 实验结果 CSV 与无线配置：`/sdcard/Android/data/com.abias.picogame/files/ExperimentData/`
   - 实验材料包与激活计划：`/sdcard/Android/data/com.abias.picogame/files/ABiasDatasets/`
2. **`active_plan.json`（材料库根目录）**
   ```json
   {
     "schemaVersion": 1,
     "datasetId": "<GUID>",
     "version": 1,
     "orderMode": "random",
     "loopEnabled": true,
     "loopCount": 1,
     "avoidAdjacentRepeat": true,
     "seed": 0,
     "updatedAt": "2026-12-30T13:30:00+08:00"
   }
   ```
3. **`wireless.json`（`ExperimentData/` 目录）**
   ```json
   {
     "serverUrl": "http://10.233.165.173:18765",
     "pairCode": "3156",
     "enabled": true
   }
   ```

---

## 五、常用编译与打包命令

1. **编译桌面工具 & 打绿色便携包**：
   ```powershell
   dotnet build Tools\ABiasMaterials\ABiasMaterials.csproj -c Release -o Tools\ABiasMaterials\Release
   # 或直接双击 Tools\ABiasMaterials\PackageRelease.bat 生成 PortableDist\
   ```
2. **UE 5.6 Android ARM64 (ASTC) 打包**（本机环境如遇 ZenServer 超时或 UBA 拦截 NDK 链接，务必带 `-NoUBA` 和本地 DDC 回退）：
   ```powershell
   $env:TEMP='D:\UE5\PicoGame\Intermediate\AndroidTemp'; $env:TMP=$env:TEMP
   & 'D:\UE5\UE_5.6\Engine\Build\BatchFiles\RunUAT.bat' BuildCookRun `
     -project='D:\UE5\PicoGame\ABias_Environment.uproject' -noP4 `
     -platform=Android -cookflavor=ASTC -clientconfig=Development -map=/Game/Maps/L_Office `
     -cook -build -stage -package -pak -archive `
     -archivedirectory='D:\UE5\PicoGame\Saved\AndroidPackage' `
     -ubtargs='-NoUBA' -additionalcookeroptions='-ddc=InstalledNoZenLocalFallback' -utf8output
   ```
3. **保留头显数据覆盖安装 APK**（切勿直接用会先卸载清空数据的 `Install_*.bat`）：
   ```powershell
   adb install -r Saved\AndroidPackage\ABias_Environment-arm64.apk
   ```

---

## 六、本轮 Git 提交记录与未入库说明

### 本地新增提交（按时间倒序，目前领先 `origin/main` 共 6 个提交，**尚未推送到远端 GitHub**）
- `8cf3156` 为桌面工具局域网 IP 下拉框增加中文网卡标注、推荐排序与刷新按钮
- `df989a5` 修复办公室重建母材质缺失静态光照标记导致 PICO 真机墙面回退默认材质的问题
- `2e12d31` 修复 PICO Neo 3 退出后再次启动因 Vulkan 磁盘 PSO 缓存导致的闪退
- `2da898f` 在 .gitignore 中忽略本机私有配置 Config/UserEngine.ini
- `7a0d14e` 实现点探测分轮无放回洗牌、外部计划加载及桌面端一键推送材料包到 PICO
- `0548e12` 新增 ControlList 规范实验材料目录、无损 PNG 刺激图库及标准 CSV 模板
- `59577bd` Update VR Expansion plugin binary for Windows
- `5688433` 实现 PICO 双通道数据导出工作台、控制表透传、双时间戳与可调 RT 筛选

### 当前工作区未入库文件
- `Content/Maps/L_Office.umap`：本机存在未提交修改，交接前请确认是否需要提交或还原。
- `Tools/ABiasMaterials/PortableDist/` 与 `Saved/AndroidPackage/ABias_Environment-arm64.apk`：属于构建产物，已在 `.gitignore` 排除，可直接本地分发使用。

---

## 七、后续待开发 / 待接入清单（供下一阶段参考）

1. **蓝图接入计划试次总数**：`BP_TrialManager` 目前默认按固定试次数（如 9 题）运行；后续可直接调用已暴露的 `UABiasDotProbeLibrary::GetDotProbeScheduleInfo` / `IsDotProbeScheduleCompleted`，让正式实验自动按 `控制表行数 × 循环次数` 精确结束。
2. **练习 / 正式自动串联与前中后三模块流程**：`UTrialExportLibrary::SetExperimentStage(Module, Phase)` 已就绪，待关卡流转与控制面板做好后调用即可自动按模块与阶段分文件导出。
3. **训练阶段（4 图视觉搜索 / 照相馆关卡）、休息与积分机制**：导出底层 `UTrialExportLibrary::AppendVisualSearchTrial` 和桌面端 4 图解析/合并已提前兼容，待玩法蓝图接入。
4. **眼动追踪拓展**：导出表已预留 `EyeGazeData` 列与 `UTrialExportLibrary::SetNextTrialEyeData` 蓝图节点，待后续启用 OpenXR EyeTracker 后填充。
5. **无线配置热重载（小优化）**：当前修改 `wireless.json` 后需重开一次游戏生效，后续可按文件修改时间在 `TrialWirelessSync::EnsureConfigLoaded` 中做热重载。
6. **推送到远端 GitHub**：确认本机真机验收全部满意且处理好 `L_Office.umap` 后，执行 `git push origin main` 同步给全队。
