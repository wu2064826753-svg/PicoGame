# PicoGame · 电梯与敌人优化测试版

本分支基于 [office/lighting-materials 的 8dfa051](https://github.com/wu2064826753-svg/PicoGame/commit/8dfa051d25f700e26141a549fbe89b3b1f6149dc)，使用 Unreal Engine 5.6。保留了新版办公室的材质与烘焙光照，补回实验流程和电梯交互，合并了敌人的主要材质，并为角色增加了多档模型精度。

## 打开项目

从 GitHub 选择并克隆 `feature/pico-lift-enemy-optimization` 分支，打开 `ABias_LiftTest.uproject`。也可以在 Windows 中双击 `Open_LiftTest.cmd`。

默认关卡是 `/Game/Maps/L_Office`。在编辑器选择从默认玩家起点运行，画面应从电梯内开始。桌面预览使用 175 厘米的相机默认高度。保留了头显追踪，实际高度需要在设备上复测。

## 测试范围

- 在 UE 编辑器中验证了出生位置、菜单显示、脚本触发的开门和敌人出现。手柄操作、首次出现帧耗时及头显画质待测。
- 该版本使用 OpenXR，未启用 PICOOpenXR。Android 测试包名为 `com.abias.picogame.agenttest`。正式打包前请确认所需的 PICO 插件和设备配置。
- 地图与 `L_Office_BuiltData.uasset` 需要一起保留。改动静态几何或场景光照后请重新构建光照。
- 角色贴图已保存在 UE 资源中，可直接加载。Saved 下的本地重导入 PNG、缓存和打包输出不随仓库分发。

详细数据与测试方法见[测试说明](测试说明.md)。
