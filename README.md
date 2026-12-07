# AutoSmeltInBag — 戴森球计划：背包便携熔炉

> A lightweight BepInEx 5.x plugin for **Dyson Sphere Program** that automatically smelts raw ores inside Icarus's inventory in the background without occupying the Mecha hand-crafting queue (`MechaForge`).

一款轻量、安全的《戴森球计划》（Dyson Sphere Program）BepInEx 插件：当伊卡洛斯背包中存在矿石时，后台定时将其按当前存档**已解锁的冶炼配方**自动转化为金属块或初级冶炼产物，**完全不占用机甲自带的手工合成队列**。

---

## ✨ 核心特性

- **零占队后台冶炼**：直接作用于机甲背包，边采矿/边拆建即可自动出块，不阻塞手工搓建筑。
- **动态 LDB 配方绑定**：启动时自动遍历游戏原生 `LDB.recipes` 提取冶炼配方，无硬编码 ID 错位风险。
  - **默认开启**：铁矿、铜矿、硅石、钛石、石矿
  - **默认暂停**（保护前期燃料与增产剂需求，可随时手动开启）：煤矿、金伯利矿石、分形硅石
- **铁矿 → 钢材虚拟直通分支**：将铁矿目标切换为钢材时，直接消耗 `3 铁矿 → 1 钢材`（需同时解锁铁块与钢材科技，按完整链路折算能耗），**绝不误吞背包里备用的铁块**。
- **渐进科技与跨档保护**：仅展示当前存档已解锁的产物分支；从后期档切回前期新档时，若配置目标未解锁，自动在内存中回退至已解锁初级产物（不覆盖原配置），绝不跨档产出未解锁物品。
- **6 大安全约束**：
  1. **成长型吞吐上限**：默认每 30 帧（0.5 秒）扫描一次，单轮批次数上限随 `mecha.replicateSpeed` 自动成长，防止单帧卡顿。
  2. **鼠标抓物保护**：玩家拖拽/抓持物品（`inhandItemId > 0`）期间自动跳过扫描，避免格子错位。
  3. **独立耗能开关 & 20% 电量安全锁**：默认按原版电弧熔炉功率（`360 kW` = `6000 J/tick`）消耗机甲能量，剩余电量低于 `20%` 时自动休眠防坠机；也可一键关闭耗能切换免费熔炼。
  4. **空间预检 + 满包零吞物回滚**：严格遵守背包格子过滤锁定（`grid.filter`）与堆叠上限，完美适配金伯利矿 `1 进 2 出` 等体积膨胀场景；异常满包时事务级完整回滚原矿与增产点数，零吞物、零地面垃圾。
  5. **增产点数（`inc`）无损继承**：自动按比例继承原矿增产等级（单件产物上限 4 点）。
  6. **产耗统计 & 可选提示**：支持同步计入当前星球生产/消耗统计，产物获得气泡提示默认静默防刷屏，可按需开启。
- **完整运行日志**：内置最近 15 条环形事务日志面板，并同步输出至 BepInEx 日志文件（`BepInEx/LogOutput.log`）便于排查；**Release 发布版已完全剥离所有 Debug 测试/注入模块**。

---

## 📦 安装方法

### 方式一：通过 Mod 管理器安装（推荐）
支持 **r2modman**、**Thunderstore Mod Manager** 或 **Gale**：
1. 在管理器中搜索并安装 **`AutoSmeltInBag`**（若从 GitHub Releases 下载 `.zip` 包，也可在管理器 `Settings -> Import local mod` 直接导入）。
2. 确保已安装前置依赖 **`BepInEx 5.x`**。
3. 点击 **Start modded** 启动游戏。

### 方式二：手动安装
1. 确保游戏已安装 [BepInEx 5.x for DSP](https://dsp.thunderstore.io/package/xiaoye97/BepInEx/)。
2. 前往本仓库 [Releases](https://github.com/ikbclxx/AutoSmeltInBag/releases) 页面下载最新发布的 `.zip` 压缩包。
3. 将压缩包内的 `plugins/AutoSmeltInBag.dll` 解压至 `<游戏目录>/BepInEx/plugins/AutoSmeltInBag/`。
4. 启动游戏即可生效。

---

## 🎮 使用方式与配置

进入游戏存档后，按 **`E`** 打开背包（或点击储物箱、熔炉、制造台连带唤出背包），背包**平直下边缘外侧**会自动挂载一条与原版深青科技风一致的 **「便携熔炉」抽屉式控制栏**（`58px` 高、与背包严格齐平，随背包扩容/拖动/缩放自适应，与左侧物流配送栏及右侧建筑窗零重叠）：
- **全局控制区（左侧）**：
  - **`[总开关]`（电弧熔炉图标）**：左键切换全局自动熔炼启用/暂停，底部配有 `2px` LED 状态条（科技青激活 / 暗灰暂停）。
  - **`[机甲供能]`（蓄电器满/空图标）**：左键切换消耗机甲能量（360 kW + 20% 低电休眠锁）/ 无消耗模式；触发 20% 低电休眠锁时底部 LED 转为琥珀橙警示。
- **动态矿石槽位区（右侧）**：
  - 随当前存档科技解锁与背包拾取渐进显隐，不剧透后期矿石。
  - **激活态**：居中显示 `30×30` 目标产物图标，左上角附带 `16×16` 原矿微缩角标，多分支矿石右上角显示分支序号（如 `1/3`），底部亮起科技青 LED 状态条。
  - **暂停态**：原矿/产物图标柔和降亮并保留清晰边界，底部 LED 熄灭。
  - **左键点击**：暂停态直接恢复启用；单分支矿石切换暂停；多分支矿石在已解锁产物间循环切换（例如 `铁块 → 磁铁 → 钢材`）。
  - **右键点击**：一键无损暂停 / 恢复该矿石熔炼，保留上次选中的产物分支。
- 悬停任意按钮均可查看原生科幻悬浮提示（配方比例、单批耗能与操作提示）。

所有配置自动持久化保存在 `BepInEx/config/com.autosmeltinbag.dsp.cfg` 中：

| 配置项 | 默认值 | 说明 |
| --- | --- | --- |
| `General.Enabled` | `true` | 插件总开关 |
| `General.UseMechaEnergy` | `true` | 开启按 360 kW 消耗机甲电量并启用 20% 休眠锁；关闭则免费熔炼 |
| `General.ScanIntervalTicks` | `30` | 扫描间隔帧数（60 帧 = 1 秒） |
| `General.BaseBatchesPerTick` | `4` | 基础单轮批次数（乘以 `mecha.replicateSpeed`） |
| `General.ShowPopupTip` | `false` | 是否弹出 `UIItemup` 获得物品提示 |
| `General.RecordPlanetStatistics` | `true` | 是否同步记录到当前星球生产/消耗统计 |
| `Diagnostics.EnableDiagnosticPanel` | `false` | 是否允许按 `F9` 打开只读诊断与日志浮窗（v2.0 起默认关闭） |
| `Logging.EchoLogsToBepInEx` | `true` | 是否将事务日志写入 BepInEx 日志（`LogOutput.log`） |
| `OreTargets.Target_*` | 按矿石默认 | 各原矿偏好目标产物 ItemID（暂停时不丢失） |
| `OreEnabled.Enabled_*` | 按矿石默认 | 各原矿是否启用自动熔炼 |

---

## 🛠️ 从源码构建

需要 **.NET SDK 8.0+**（目标框架为 `net472`，工程已自动引用 `Microsoft.NETFramework.ReferenceAssemblies.net472`）：

1. 复制 `Directory.Build.props.example` 为 `Directory.Build.props.user`，并填入你本机的游戏 `Managed` 目录与 `BepInEx` 路径。
2. 执行发布构建（自动剥离 `#if DEBUG` 调试模块，保留运行日志）：
   ```bash
   dotnet build -c Release
   ```
3. 如需本地调试（包含 `F9` 边界故障注入器与单步调度器）：
   ```bash
   dotnet build -c Debug
   ```

---

## 📄 开源协议

本项目基于 [MIT License](LICENSE) 开源。
