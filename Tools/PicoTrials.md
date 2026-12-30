# PICO 点探测实验数据

## 电梯门材料导入验收

用桌面程序导入点探测材料包后，在本机的 `Config/DefaultGame.ini` 末尾添加以下配置。填写导入版本目录中 `dataset.json` 的 `datasetId` 和 `version`，然后重新打开工程。

```ini
[ABias.DotProbe]
DatasetId=<导入材料的 ID>
Version=1
```

测试用的是 Unity 原版 `tt1.csv`，包含一条试次、两张图片，目标位置为左。一行材料会在现有区段内重复使用。本机导入的材料位于 `Saved/ABiasDatasets`。

打开 `L_Office`，从「开始游戏」进入点探测。提示图出现时，左右电梯门会显示试次表对应位置的图片。可在输出日志搜索 `LogABiasDotProbe` 核对 CSV 行、两张图的相对路径和目标方向。在 UE 5.6.1 的 PIE 验证中，第一条试次读取了 CSV 第 2 行，两张导入纹理都已绑定到相应电梯门的 `PhotoTexture` 材质参数，目标为左。PICO 真机验收待进行。

## 取回结果

### 方式一（推荐）：使用 Windows 桌面工具 `Tools/ABiasMaterials/Release/ABiasMaterials.exe`

双击打开后点击右上角 **「数据导出」**（不依赖 Python 或完整 Android SDK）：
1. **USB 增量拉取**：连接开启 USB 调试的 PICO 头显，点击「刷新」→「从 PICO 增量拉取数据（USB）」。如需拷贝给其他普通 Windows 电脑使用，先在本机运行 `Tools/ABiasMaterials/PackageRelease.bat` 生成自带精简 `adb` 的 `PortableDist/` 文件夹。
2. **局域网无线接收**：在桌面工具开启「无线接收」（默认启用 4 位配对码校验），插一次 USB 点「通过 USB 写入无线配置到 PICO」后即可拔线；之后头显在同局域网内完成试次会自动异步推送到电脑（本地 CSV 始终先落盘，断网不丢数据）。
3. **被试信息对齐与可调 RT 筛选**：支持导入被试名单 CSV（`被试编号/UID`、`学号`、`电话号码`、`组别`）一一绑定或双击补录；默认沿用游戏蓝图变量 `MinRT_ms` / `MaxRT_ms` / `TargetLimit_ms`，也可在桌面端随时调整区间重算有效数据。
4. **科研 Excel 导出**：支持按规范单场独立导出（前测/训练/后测 × 练习/正式分开输出）以及多场一键合并总表，每份 `.xlsx` 自动生成 4 张表：`有效实验数据`、`全部原始数据`（保留头显原始 `ValidRT` 与桌面筛选分列）、`场次汇总统计`、`数据来源说明`。

### 方式二（命令行备用）：使用 `ExportPicoTrials.bat` / `adb pull`

1. 在已安装本版本游戏的 PICO 上进行实验。第一次进入反馈阶段时创建 CSV，此后每个试次追加一行并关闭文件。
2. 实验结束后，使用数据线连接一台已开启 USB 调试的头显，允许本机调试。双击 `Tools/ExportPicoTrials.bat`。脚本使用本机 UE 5.6 自带的 Python 3 和 Android SDK 的 ADB，也支持 PATH 中的 python、adb。
3. 打开的 `Saved/PicoExports/取回时间/` 中包含头显历次 CSV 和逐文件转换的 XLSX。正式数据请另存到项目外，清理 Saved 或卸载应用前先备份。

头显路径为 `/sdcard/Android/data/com.abias.picogame/files/ExperimentData/`。只取 CSV 可以运行以下命令。

```powershell
adb pull /sdcard/Android/data/com.abias.picogame/files/ExperimentData ./PicoData
```

编辑器运行时文件在 `Saved/ExperimentData/`。在项目根目录可运行 `python Tools/pico_trials.py --local Saved/ExperimentData`，会在 CSV 旁生成同名 XLSX，重复运行会覆盖同名 XLSX。

## 中文表头与数据来源

电脑端的 Excel 包含“实验数据”和“数据来源”两张表。第二张按列说明原始字段、取值来源和判定规则。中文表头 CSV 保存在取回目录内的 `中文表头` 子目录，使用 UTF-8 BOM 编码。原始 CSV 保留英文列名，便于追溯。转换工具从同目录的 `trial_fields.json` 读取中文说明，移动工具时请一起保留该文件。

## 文件和字段

每个 BP_TrialManager 实例首次导出时生成 UTC 时间和随机 ID。默认 Series 为 DotProbe。可在蓝图实例上指定 Series，例如 Pre_Practice 或 Pre_Formal。切换 Series 将分文件写入。当前流程尚未自动划分练习、正式与不同模块，也未接入 Excel 控制表。

| 列名 | 含义 |
| --- | --- |
| TimeUTC、Series、Trial | 进入反馈并记录时的 UTC 时间、实验标签、当前试次序号 |
| LeftImage、RightImage | 左右刺激纹理的 UE 资源路径 |
| Target、RESP | 目标位置、目标阶段首次作答位置。Left 左，Right 右，None 未作答 |
| RT_ms | 从躯干中心首次无遮挡到首次受理作答的游戏实时时钟差，单位毫秒。未作答留空 |
| ACC | 位置一致为 1，错误或未作答为 0 |
| Timeout | 未作答为 1，已作答为 0 |
| ValidRT | 已作答且 RT 处于 MinRT_ms 至 MaxRT_ms 范围内并未超过 TargetLimit_ms 时为 1。过快等无效反应保留原始 RT 和位置 |
| Fixation_ms、Interval1_ms、Cue_ms、Interval2_ms、TargetLimit_ms、Feedback_ms | 该试次的计划时长，两个间隔取蓝图本次抽到的值 |
| MinRT_ms、MaxRT_ms | 当前反应时间有效范围 |
| RTOrigin | ChestVisible 表示采用中心可见计时。旧版原始 CSV 没有此列，其 RT 从进入目标状态、开始开门时算起 |

## 中心可见与计时

BP_ElevatorDoor 以 5 倍速播放 500 毫秒的开门动画，计划开门时长为 100 毫秒。关门时恢复 1 倍速。30 毫秒指部分露出到基本露出的目标时间差，不指完整开门时间。

BP_TrialManager 在开门前进入等待状态。每帧在门板和相机更新后，检查当前玩家相机到敌人 spine_03 的视线。检测会排除玩家本身、手枪、界面碰撞和隐藏部件。中心点在视野前方、门板和场景均未挡住视线的第一帧，同步记录 RT 起点和作答窗口起点。等待阶段的按键不计入反应。有效窗口内只受理首次作答。

实机日志中 ProbeChestVisible 的 openToChestMs 表示从开始开门到中心可见的游戏时钟差。若一直无法看见躯干中心，则保持等待，超过 2 秒显示调试提示，不把遮挡误记为超时。出现提示时应检查相机朝向、遮挡物与骨骼位置。

射线给出的是按游戏帧采样的几何可见时刻。头部位置、姿势及帧间隔会影响实际呈现，正式实验前仍需在头显上测量。旧版数据无法事后准确换算成新版 RT，请分开分析。
