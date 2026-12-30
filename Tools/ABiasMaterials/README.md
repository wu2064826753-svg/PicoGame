# ABias 实验材料

Windows 上双击 [ABiasMaterials.exe](Release/ABiasMaterials.exe) 即可打开。也可以在窗口右上角选择「安装到电脑」，将程序安装到当前 Windows 用户的应用目录。之后从开始菜单搜索「ABias 实验材料」。程序使用 Windows 自带或可安装的 .NET Framework 4.8。

## 导入实验材料包

1. 保持导入类型为「实验材料包（CSV 与图片）」，选择点探测或视觉搜索的 UTF-8 CSV。
2. 选择 CSV 图片引用对应的根目录。对 Unity 原版样表 `ABias/input/tt1.csv`，根目录为 `ABias/Assets/StreamingAssets/TestImg`。如果 CSV 引用 `tt1/example.png`，文件夹里应有 `tt1/example.png`。
3. 选择表格中的一行可核对图片。确认「保存到」的路径后，点「检查并导入」。有缺图、坏图或表格错误时，按预览下方的行列和文件名修正。
4. 成功后点「打开保存位置」，可看到 `trials.csv`、`images` 和 `dataset.json`。保存的 CSV 和图片保留原始文件内容。导入过程中会先写入临时目录，通过检查后再发布版本目录。

F 盘工程内的便携版默认保存到 `PicoGame/Saved/ABiasDatasets`。可改选其他目录。UE 蓝图可将生成版本里的 `trials.csv` 传给 `Read Csv`，再将表和 `images` 路径传给 `Preload Images`。游戏使用哪套材料由试次蓝图选择。

## 导入单独的文件

- 选择「CSV 文件」可导入一份普通 UTF-8 CSV，保存在材料库的 `Inbox/CSV`。
- 选择「图片文件」可多选 PNG、JPG、JPEG，保存在材料库的 `Inbox/Images`。图片长宽最高为 4096 像素。
- 「修改」保留后续版本修改入口；右上角「数据导出」按钮可切换到 **PICO 实验数据导出工作台**。

## 导出 PICO 实验数据（USB + 局域网无线）

点击窗口右上角「数据导出」即可进入数据导出工作台（再点「返回材料导入」可切回导入界面），无需安装 Python 或整套 Android SDK：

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
- Unity 的 `tt1.csv` 导入 1 条试次、2 张图片，`VS1.csv` 导入 3 条试次、11 张不同图片。核对了原始 CSV、图片和保存版本中的文件内容。
- 单独 CSV 导入验证了 UTF-8 BOM、带引号字段和字段内换行。单独图片导入验证了 PNG 和 JPEG，缺图和坏图测试没有发布不完整的目录。
- 在 F 盘 `PicoGame` 的 UE 编辑器中读取了桌面程序生成的点探测材料包，并预加载了两张纹理。
