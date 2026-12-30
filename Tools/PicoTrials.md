# PICO 点探测实验数据

## 电梯门材料导入与随机/顺序出题

推荐使用桌面工具 `Tools/ABiasMaterials/Release/ABiasMaterials.exe`（或绿色包 `PortableDist/ABiasMaterials.exe`）直接导入 [ControlList](../ControlList/README.md) 下的控制表并推送到 PICO，**无需再手改 `Config/DefaultGame.ini` 或重新打包 APK**：

1. 在「材料导入」页选择试次控制表（如 `ControlList/前后测/正式/pre_formal.csv`，会自动填入 `ControlList` 图片根目录），点「检查并导入」。
2. 在左侧下方「实机出题顺序与推送到 PICO」区选择该材料包，设置 **随机读取（分轮无放回洗牌）** / **顺序读取**、循环开关与循环次数、防跨轮连号、随机种子（`0` 为每次自动随机）。
3. 点击「写入本地配置（供编辑器测试）」或「一键推送材料包与配置到 PICO（USB）」，将材料包与 `active_plan.json` 写入 `ABiasDatasets/`（PICO 路径为 `/sdcard/Android/data/com.abias.picogame/files/ABiasDatasets/`）。
4. UE 运行时优先读取 `active_plan.json`（不存在时仍回退兼容 `Config/DefaultGame.ini` 的 `[ABias.DotProbe]`），每试次整行绑定读取左图、右图、靶点与控制表 D–J 列，并在导出 CSV 中自动附带 `ControlCsvLine`、`OrderMode`、`RandomSeed` 溯源列。
5. 控制表前 9 列为点探测标准表头，第 10 列起支持追加伪随机间隔等自定义扩展列（不得与导出保留字段重名）。若需蓝图按计划试次总数自动结束，可调用 `GetDotProbeScheduleInfo` 或 `IsDotProbeScheduleCompleted`。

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
