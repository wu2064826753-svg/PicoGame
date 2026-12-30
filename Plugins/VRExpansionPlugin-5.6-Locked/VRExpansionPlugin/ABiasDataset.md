# ABias 实验材料导入

在蓝图中搜索 `ABias > Experiment Files`。这些节点来自 `VRExpansionPlugin` 的运行时模块，可用于编辑器和 Android 游戏。

电脑上也可以用 [ABias 实验材料桌面程序](../../../Tools/ABiasMaterials/README.md)生成同样的材料包。将它保存的 `trials.csv` 和 `images/` 交给蓝图的 `Read Csv` 和 `Preload Images`。

| 节点 | 输入和结果 |
| --- | --- |
| Get Dataset Root | 返回当前设备的实验材料目录。Windows 使用工程的 `Saved/ABiasDatasets`。Android 优先使用应用专属外部文件目录下的 `ABiasDatasets`。 |
| Read Csv | 读取一份 UTF-8 CSV，返回实验类型、表头和每行原始字段。每行还包含源文件行号及规范化后的图片路径。 |
| Load Image | 读取 PNG、JPG 或 JPEG，返回运行时 Texture2D，可直接用于 UMG 或材质。 |
| Validate Dataset | 输入 CSV 文件和图片根目录，检查每张引用的图片是否可以解码。返回 CSV 行列和错误原因。 |
| Import Dataset | 将通过校验的 CSV 和引用图片保存为一套新材料，返回材料 ID、版本、CSV 路径、图片目录和数量。 |
| Preload Images | 在开始试次前，按图片相对路径创建一组已加载的纹理。将输出 Map 保存为蓝图对象变量，在试次中按该行的 Image Paths 取图。 |

推荐接线顺序为 Import Dataset → Read Csv → Preload Images。读表和预加载都使用 Import Dataset 返回的已保存路径。任一步失败时显示报告并暂停开始实验。预览单张图片可直接调用 Load Image。

Windows 可在蓝图中传入 CSV 和图片目录的绝对路径。PICO 开发机可通过项目已有的 USB 调试流程传入材料。可在运行时查看 Get Dataset Root 返回的设备路径，把待导入的 CSV 和图片放到其下的独立子目录，再把两条实际路径传给导入节点。图片路径相对于传入的图片根目录，复制时保留图片子目录。

## Unity CSV 兼容

- 点探测使用现有 9 列中文表头，每行前两列是左图、右图。
- 视觉搜索使用现有 8 列中文表头，每行前四列是左上、右上、左下、右下。正确面孔位置为 1 到 4。
- CSV 支持 UTF-8 BOM、CRLF、引号字段、转义双引号和引号内换行。原始文件按字节保存。
- 解析图片引用时可去掉前置的 Unity 情绪标签和 `TestImg/` 前缀，并统一斜杠。如 `(中性)tt1/example.png` 对应图片目录中的 `tt1/example.png`。
- 单份 CSV 支持至 8 MiB，单图支持至 32 MiB 和 4096 像素边长。预加载节点的预算为 256 MiB RGBA 像素数据。
- CSV 行列从 1 开始，文件级错误为 0。重复引用同一张图时只加载一次，跨平台材料应统一图片路径的大小写。

## 材料格式与修改接口

每次导入新建一套材料，初始版本为 1。目录结构为 `ABiasDatasets/<datasetId>/<version>/`。版本目录内有 `trials.csv`、`images/` 和 `dataset.json`。图片按 CSV 中的相对目录保存。清单最后发布，只有存在有效清单的目录才代表一个已完成的版本。

```json
{
  "schemaVersion": 1,
  "datasetId": "137f527c-6848-4257-9659-74a9a9630056",
  "version": 1,
  "experimentType": "dotProbe",
  "csvFile": "trials.csv",
  "imageDirectory": "images",
  "trialCount": 1,
  "imageCount": 2
}
```

后续小程序可按同一格式读取、修改和导出材料。计划中的 UpdateDataset 请求包含 `datasetId`、`expectedVersion`、可选的完整替换 CSV，以及可选的图片替换列表。每个图片条目包含 `relativePath` 和待导入文件。新版以预期版本为基线合并替换内容，整包重新校验，通过后发布下一版本。若当前版本与 `expectedVersion` 不符，则返回冲突和当前版本号。正在进行的试次持有既定版本的材料路径和纹理，新版供下一次实验选择。

本次实现的入口是读取、校验、导入和纹理加载。UpdateDataset 的传输方式和执行逻辑由后续小程序阶段实现。

## 本次验证

- UE 5.6.1 Win64 编译通过，已把验证后的运行时 DLL 安装到 F 盘 PicoGame 副本。已打开的编辑器需重新打开工程才能加载新版。
- 原版 `tt1.csv` 导入 1 条试次和 2 张图，`VS1.csv` 导入 3 条试次和 11 张不同的图。检查了保存前后的原始 CSV 和图片字节、PNG/JPEG 纹理创建、带引号的 UTF-8 CSV、损坏文件和缺图时的清理。
- F 盘 PicoGame 的 UE 命令行验证确认，插件生成的纹理可以绑定到 `M_StimulusPhoto` 的纹理参数。
- PICO 真机验证待进行。本次测试时 ADB 未发现已连接设备。
