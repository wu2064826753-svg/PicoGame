# ABias_Environment (PicoGame)

> **分支开发说明**　[角色图集与 LOD、三个办公室子关的加载方式及测试记录](分关与角色修改说明.md)
### Unreal Engine 5.6 + PICO OpenXR · 高校课题组 VR 交互与实验游戏项目

> **项目简介 / Overview**  
> 本项目为高校导师指导下的真实 **VR 交互研发项目**，基于 **Unreal Engine 5.6** 与 **PICO OpenXR** 构建，面向 **PICO Neo 3** 一体机平台。工程在虚拟办公室（`L_Office`）场景中集成 VR 角色控制、沉浸式菜单与对话、电梯场景流转、情绪视觉刺激与道具交互（含手枪射击等机制），并已走通 Android ARM64 APK 打包与实机 OpenXR 启动流程。

---

## 一、 核心模块与功能 / Key Modules

* **VR 基础框架与实机适配**：基于 UE 5.6 + `PICOOpenXR` 插件，实现 PICO Neo 3 手柄输入映射、开发版实时帧率显示、OpenXR 启动引导与 Android ARM64 构建配置。
* **场景与交互系统**：
  * 办公室主场景（`L_Office`）与电梯交互流转；
  * VR 沉浸式 UI 菜单、对话引导与实验提示触发；
  * 角色集成（Quantum 角色）、道具拾取与手枪射击交互优化；
  * 多类别情绪视觉刺激素材管理（喜、怒、哀、惧、厌、惊、中性）。

---

## 二、 团队协作与贡献记录 / Team Collaboration & Contributions

本项目由指导老师带队、多名成员协同推进（详见 Git 提交记录）：
* **核心 VR 逻辑与场景迭代（`wu2064826753-svg` / `Wu`，20/24 次主要提交）**：负责 VR 玩法蓝图、输入映射、办公室场景与实验交互提示、Quantum 角色集成、实验交互优化及开发版帧率监控模块。
* **实机打包与射击优化（合作者 `DabaDev74`）**：负责手枪射击手感修正优化，以及 PICO Neo 3 Android 打包、OpenXR 启动与手柄绑定修复。

---

## 三、 首次打开工程 / Getting Started

1. 安装 **Unreal Engine 5.6**，并为该引擎安装兼容的 **PICO OpenXR** 插件。
2. 克隆仓库并打开工程文件：

   ```powershell
   git clone https://github.com/wu2064826753-svg/PicoGame.git
   cd PicoGame
   Start-Process .\ABias_Environment.uproject
   ```

3. 等待编辑器完成首次资源初始化。如果提示缺少 `PICOOpenXR`，请确认插件已正确安装至打开工程所用的 UE 5.6 实例或 `Plugins/` 目录。

---

## 四、 仓库目录与协作规范 / Repository Structure

| 路径 | 用途与提交方式 |
| :--- | :--- |
| `ABias_Environment.uproject` | 工程入口，记录引擎版本与启用的插件配置 |
| `Config/` | 团队共享的渲染、输入、OpenXR 与 Android 打包配置 |
| `Content/` | 蓝图、材质、角色、关卡与实验交互资源（修改后需连同 `.uasset`/`.umap` 依赖一起提交） |
| `DerivedDataCache/`、`Intermediate/`、`Saved/`、`Binaries/` | 本机缓存与构建产物，已通过 `.gitignore` 排除 |

### 多人协作约定
- 从最新 `main` 创建任务分支，完成后通过 Pull Request 合并并注明改动与测试步骤。
- 修改共享蓝图或关卡前请先与队友同步路径，避免 UE 二进制资产冲突。
- 移动或重命名资产时务必在 UE Content Browser 中操作并执行 `Fix Up Redirectors`。
