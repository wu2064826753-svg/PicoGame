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
- 「修改」「导出」保留交互入口。后端的 `IDatasetMaintenance` 定义了按预期版本修改和按指定版本导出的接口。后续接入时，修改成功会生成新版，导出会读取指定版本。

## 本次验证

- Windows 便携版可启动，从程序内完成了当前用户安装并验证开始菜单快捷方式。
- Unity 的 `tt1.csv` 导入 1 条试次、2 张图片，`VS1.csv` 导入 3 条试次、11 张不同图片。核对了原始 CSV、图片和保存版本中的文件内容。
- 单独 CSV 导入验证了 UTF-8 BOM、带引号字段和字段内换行。单独图片导入验证了 PNG 和 JPEG，缺图和坏图测试没有发布不完整的目录。
- 在 F 盘 `PicoGame` 的 UE 编辑器中读取了桌面程序生成的点探测材料包，并预加载了两张纹理。
