# ABias 实验材料

Windows 上双击 [ABiasMaterials.exe](Release/ABiasMaterials.exe) 即可打开。也可以在窗口右上角选择「安装到电脑」，将程序安装到当前 Windows 用户的应用目录。之后从开始菜单搜索「ABias 实验材料」。程序使用 Windows 自带或可安装的 .NET Framework 4.8。

## 导入实验材料包

1. 选择「实验材料包（表格与图片）」→「选表格…」，打开 Excel 工作簿（`.xlsx`）或 UTF-8 CSV。无需安装 Excel。XLSX 文件及解压后总大小均限 16 MiB；CSV 源文件及最终生成的 `trials.csv` 均限 8 MiB。
2. 程序从首个表头匹配的工作表按列名提取点探测 9 列或视觉搜索 8 列，忽略大小写、列序和额外字段。例如 `left_pic`、`right_pic`、`情绪面孔类型` 可映射到左图、右图、情绪类型。公式优先取缓存结果，缺少缓存时支持单元格引用、字符串和 `&` 拼接。其他公式请先在 Excel 中重算并保存。
3. 程序用第一张图查找图片根目录。可选中任一行核对缩略图，必要时手选 `ControlList`、`some_list` 或 Unity 的 `Assets/StreamingAssets/TestImg`。程序兼容反斜杠、目录前缀及 `测量/`（兼容旧写法 `测评/`）与 `前后测/` 的兜底互换。
4. 确认保存位置，点「检查并导入」。检查通过后发布 `dataset.json`、`images/` 和无 BOM 的 UTF-8 `trials.csv`。表中图片路径使用正斜杠，大小写与打包文件一致。缺图或坏图会显示对应的行列和文件名。

## 配置随机/顺序出题并一键推送到 PICO（免重新打包 APK）

导入点探测材料包后，在「材料导入」页左侧下半区可直接配置实验运行计划：

1. 在材料包下拉框中选择已发布的点探测材料包（导入新包后会自动选中最新一套）。
2. 选择出题顺序：**随机读取（分轮无放回洗牌）**或**顺序读取**，并设置是否启用循环、循环次数（1~100）、防跨轮连号，以及随机种子（`0` 表示每次自动生成独立种子，非 `0` 可复现固定顺序）。
3. 点击 **「写入本地配置（供编辑器测试）」** 会在本地材料库写入 `active_plan.json`；点击 **「一键推送材料包与配置到 PICO（USB）」** 会自动校验已连接的唯一 PICO 头显及目标应用，原子推送材料包和 `active_plan.json` 到头显 `/sdcard/Android/data/com.abias.picogame/files/ABiasDatasets/`。
4. 后续更换刺激图片库、切换随机/顺序或改循环次数，直接再次推送即可，无需重新打包安装 APK。导出结果 CSV 会自动附带 `ControlCsvLine`（控制表原行号）、`OrderMode`（出题读取模式）与 `RandomSeed`（随机洗牌种子）便于追溯。

## 导入单独的文件

- 选择「表格文件（XLSX / CSV）」可预览第一张非空工作表或 UTF-8 CSV 的全部列。原文件按原名保存在材料库的 `Inbox/CSV`。
- 选择「图片文件」可多选 PNG、JPG、JPEG，保存在材料库的 `Inbox/Images`。图片长宽最高为 4096 像素。

## 调整实验参数并下发 PICO（Params | 实验参数）

点击顶栏中间的「Params | 实验参数」可调整点探测 12 个核心参数与阶段标签，实时预览单试次时间轴：

1. **试次计时（ms）**：注视点时长（`FixationPointTime`）、间隔 1 上下限（`Interval1Min/Max`）、情绪面孔时长（`CueTime`）、间隔 2 上下限（`Interval2Min/Max`）、目标作答时限（`TargetTime`）、反馈时长（`FeedbackTime`）。下限与上限填相同数值即为固定时长。
2. **有效 RT 判定与场次标签**：头显端最小/最大有效 RT（`ReactionTimeMsMin/Max`）、系列名（`Series`）、是否导出本场 CSV（`ExportSession`）、以及写入头显原始 CSV 的模块（前测/训练/后测）与阶段（练习/正式）。
3. **保存与下发**：点击「仅保存到本地（编辑器测试）」同步写入材料库、`Saved/ExperimentData/experiment_config.json` 与本机记忆目录；点击「一键推送实验参数到 PICO（USB）」原子推送到头显 `/sdcard/Android/data/com.abias.picogame/files/ExperimentData/experiment_config.json`，重开一次头显实验即刻生效。

## 导出 PICO 实验数据（USB + 局域网无线）

点击窗口顶栏中间的「数据导出」进入数据导出工作台，点击「材料导入」可切回导入界面。无需安装 Python 或整套 Android SDK。

1. **USB 有线增量拉取**：
   - 工具自动查找同目录 `adb\adb.exe`、系统 `PATH`、`ANDROID_HOME` 或用户手动指定的 `adb.exe`（路径仅保存在当前用户私有目录 `%LocalAppData%\ABiasMaterials\adb_path.txt`）。
   - 插上已开 USB 调试的 PICO 头显，点击「刷新」→「从 PICO 增量拉取数据（USB）」，自动跳过未变更文件、只拉取新增或追加试次的文件。
   - 如需给其他未装 Android SDK 的 Windows 电脑分发，可运行 `PackageRelease.bat` 生成带最小 `adb` 的 `PortableDist/` 绿色包。
2. **局域网无线接收（免管理员权限）**：
   - 点击「开启无线接收」，可开启 4 位配对码校验（默认开启，保护学号和手机号）并查看本机局域网地址。
   - 插一次 USB 线点「通过 USB 写入无线配置到 PICO」，会把当前局域网地址和配对码写入头显 `ExperimentData/wireless.json`；之后拔下数据线，头显在同局域网下每写完试次会自动后台异步推送到电脑端，断网时照常本地落盘不丢数据。
3. **被试名单导入与对齐**：
   - 支持导入 UTF-8 或 Excel 保存的 GBK 被试名单 CSV（自动识别 `被试编号/UID`、`学号`、`电话号码`、`组别`）。
   - 支持对单场记录下拉绑定、按记录时间顺序批量对齐（默认跳过已有绑定，冲突时先确认），也支持双击表格单元格直接补录或修改模块（前测/训练/后测）与阶段（练习/正式）。
4. **可调 RT 筛选与 4 表科研 Excel 导出**：
   - 默认沿用游戏记录自带的 `MinRT_ms` / `MaxRT_ms` / `TargetLimit_ms` 变量，也可切换为自定义最小/最大 RT 区间一键重算。
   - 支持**单场分别导出**（满足练习/正式分开导出要求）和**勾选多场一键合并总表**，每个 `.xlsx` 自动包含 4 张工作表：`有效实验数据`（已剔除超时与异常 RT）、`全部原始数据`（保留头显原值 `OriginalValidRT` 与桌面筛选列 `DesktopValidRT` / 剔除原因）、`场次汇总统计`、`数据来源说明`，支持超过 26 列和控制表 D–J / F–I 原样透传列。

## 本次验证

- Windows 便携版可启动，从程序内完成了当前用户安装并验证开始菜单快捷方式。
- Unity 的 `tt1.csv` 导入 1 条试次、2 张图片，`VS1.csv` 导入 3 条试次、11 张不同图片。
- 单独 CSV 导入验证了 UTF-8 BOM、带引号字段和字段内换行。单独图片导入验证了 PNG 和 JPEG，缺图和坏图测试没有发布不完整的目录。
- 在 F 盘 `PicoGame` 的 UE 编辑器中读取了桌面程序生成的点探测材料包，并预加载了两张纹理。
