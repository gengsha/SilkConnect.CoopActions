# SilkConnect.CoopActions

> [!IMPORTANT]
> **玩法与代码来源声明（请务必阅读）**
>
> - 本项目是面向 [SilkConnect](https://github.com/gengsha/SilkConnect) 的**非官方、可选、独立合作玩法拓展包**。
> - 本拓展包中的全部**多人合作动作与双人灵丝组合技的玩法创意、判定规则、视觉思路及核心参考实现，均来源于 [JadeWithinInk/SSMP](https://github.com/JadeWithinInk/SSMP)**（参考主线提交 `24335cf` · `v0.7.8` 及 `Unreleased` PR #255，基于 `Extremelyd1/SSMP` 与 `Candy-649/SSMP`，原仓库以 **LGPL-2.1-or-later** 开源）。
> - 如果你想体验完整的共享存档联机以及原作者持续更新的一体化合作玩法，**强烈建议直接使用原项目 [JadeWithinInk/SSMP](https://github.com/JadeWithinInk/SSMP)**。
> - 本拓展包不对外宣传引流，仅服务于希望保留 `SilkConnect` 独立存档/权威战斗/整套图集皮肤底座、同时可选开启双人合作动作与组合技的玩家。
> - **防打扰声明**：本拓展包的任何适配问题、冲突或 Bug，**请全部反馈至本仓库，切勿去打扰 `JadeWithinInk`、`Candy-649` 或 `Extremelyd1`**。

---

## 简介与定位

`SilkConnect.CoopActions` 以独立 BepInEx 插件形式运行在 **`SilkConnect 0.2.5+`** 公开扩展层（`SilkConnect.Api` v1）之上，适配《空洞骑士：丝之歌》`1.1.33502`（Steam build `27590378`），通过 `SilkConnect` 内置的可选扩展通道 `SilkConnectExt` 协商能力（同时兼容局域网直连与 Steam 联机大厅），**支持单边安装平滑降级**：

- 房主未安装本拓展包时，客机拓展包自动休眠，不阻断进房。
- 房主已安装、部分客机未安装时，未安装拓展包的队友仍可正常游玩 `SilkConnect`，仅在双方均已就绪相同拓展包协议版本的队友间启用合作互动。
- 本拓展包**不包含**队友状态栏 HUD、战后战报、骑手帽外观或共享存档机制，严格聚焦合作动作与双人灵丝组合技。

## 使用详细手册

### 1. 安装与卸载

#### 方式一：一键安装器（推荐）

1. 先确保已安装 **[SilkConnect](https://github.com/gengsha/SilkConnect/releases/latest) `>= 0.2.5`**（其一键安装器已内置 BepInEx 5 与 SSMP）。
2. 前往 [Releases](https://github.com/gengsha/SilkConnect.CoopActions/releases) 下载 **`SilkConnect.CoopActions-x.y.z.zip`**（不要下载 Source code），**完整解压**到任意文件夹并先关闭游戏。
3. 双击运行「**`一键安装.exe`**」（英文系统也可运行 `CoopActionsInstaller.exe`）：
   - 自动识别各盘 Steam 游戏库中的《空洞骑士：丝之歌》，也可手动选择 `Hollow Knight Silksong.exe`。
   - **前置版本校验**：自动检测目录中是否已安装 `SilkConnect >= 0.2.5`（含 BepInEx 5）。若未安装或版本过低（如 `0.2.4`），**安装会直接中止并弹出 SilkConnect 官方下载引导**（支持一键打开 Releases 下载页、复制链接与安装后重新检查）。
   - 检测通过后点击 **「安装 / 更新」** 即可自动校验、备份并安装；需要卸载时再次打开安装器点击 **「卸载并恢复」**，仅移除本拓展包，不影响 `SilkConnect` 主包、BepInEx、其他模组或当前个人存档。
   - 命令行静默模式：`一键安装.exe --detect` / `--inspect "<游戏目录>"` / `--install "<游戏目录>"` / `--uninstall "<游戏目录>"`。

#### 方式二：手动安装

1. 确保已安装 BepInEx 5 与 [SilkConnect](https://github.com/gengsha/SilkConnect/releases/latest) `>= 0.2.5`。
2. 将压缩包内的 `payload\BepInEx\plugins\SilkConnect.CoopActions.dll` 复制到游戏目录：
   ```text
   <游戏目录>\BepInEx\plugins\SilkConnect.CoopActions.dll
   ```
3. **卸载**：直接删除 `BepInEx\plugins\SilkConnect.CoopActions.dll` 即可，不会影响 `SilkConnect` 主包或个人存档。

---

### 2. 按键配置与 F8 设置菜单

启动游戏后按 **`F8`** 打开 `SilkConnect` 设置菜单，进入 **「合作玩法拓展包」** 子页，即可查看连接/就绪状态并调整以下配置：

- **本机合作键（键盘）**：默认 **`G`**，可选 `G / H / V / X / Tab / 禁用键盘（仅手柄）`，与 `SilkConnect` 内置快捷键（`F1/F3/F6/F8/F9/F10`）零冲突；联机中随时可改。
- **本机合作键（手柄左摇杆 `L3`）**：默认开启，按下左摇杆即可直接替代键盘合作键，可独立开关。
- **房主规则（总开关 + 10 项分项开关）**：
  - 房主可在离线或**开房后**随时开关总开关或任意分项（借力跳跃、灵丝牵引、援助回血、抓起与抛出、救援茧蠕动、互相碰针、协同格挡、交叉丝线、合奏共鸣、双人灵丝组合技），修改后**实时同步到全体已安装拓展包的成员**；
  - 客机在房间内只读查看房主同步下来的生效规则（本机快捷键仍可自由调整）。

> 下文统一用 **`合作键`** 代指你在 F8 中设置的键盘合作键（默认 `G`）或手柄左摇杆 `L3`。

---

### 3. 九项多人合作动作

| 合作动作 | 触发操作 | 条件与效果说明 |
|---|---|---|
| **互相碰针**<br>Friendly Clash | 与队友面对面同时挥针（`攻击`） | 针锋相交迸出火花并播放金铁脆响，支持精准碰针连段反馈；**不造成伤害、击退或回丝**。 |
| **合奏共鸣**<br>Needolin Duet | 5u 内与队友同时演奏织忆琴（`Needolin`） | 自动牵起金色乐丝，增强灵丝粒子并叠加短和声反馈。 |
| **救援茧蠕动与破茧**<br>Rescue Cocoon Crawl | 倒地进入救援茧（未观战）后按左右 / 跳跃方向 | 可在安全平地小幅蠕动、轻蹦与晃动提醒队友位置；被队友救起时双端播放破茧光效与音效。 |
| **援助回血**<br>Assist Heal | **按住 `合作键`** 面向附近受伤队友，按 **`回血/缚丝`** | 消耗施法者一次缚丝灵丝，为目标队友恢复最多 **2 格血**（不会溢出上限）；施法被打断自动退还灵丝。 |
| **借力跳跃（撑针踩头）**<br>Co-op Bounce | **地面**：按住 **`合作键 + 下`** 架针<br>**空中**：长按 **`合作键`**（0.14s）架针 | 队友空中下劈命中架针者可获得更高二段弹跳与横向加速，**每 0.30s 可不落地连续弹跳**；零伤害、零回丝。 |
| **灵丝牵引**<br>Silk Tether | 站稳地面按 **`合作键 + 上`** | 自动向同房清晰视线的队友出针，经短暂蓄力后将队友直线拉向自己；拉抵身旁时若双方状态空闲会**自动无缝接住进入背负**。按 `跳跃 / 攻击 / 合作键` 可随时中途打断；Boss 战与锁门遭遇战中自动停用。 |
| **抓起与抛出队友**<br>Carry & Throw | **抓起**：安全处靠近队友**轻按 `合作键`**<br>**抛出**：背负中再次**轻按 `合作键`**<br>**跳脱**：被背者按 **`跳跃`** 或 **`合作键`** | 被背者紧凑挂于背负者身侧随行移动；再按合作键沿面朝方向将队友高抛出去。若被背者已装备「丝刃冲刺（Sharpdart）」且背负者灵丝足够，抛出时消耗背负者一次灵丝技费用，令被背者顺势免费发动飞针冲刺。Boss 战与锁门遭遇战中自动停用。 |
| **交叉丝线与缠翅坠地**<br>Cross Silk & SilkSnare | **拉线**：按住 **`合作键 + 攻击`**<br>**剪线**：任意一方再次按 **`合作键`**<br>**下劈追击**：悬停期内下劈被困飞怪 | 自动连线同房最近可用队友，触碰敌人造成 **5 点** 权威伤害（0.65s 冷却）。扫中普通**飞行怪**且下方为安全实心地面时触发**缠翅坠地**（单次最多 3 只）：悬停 0.4s → 狠砸落地（按高度造成 5/10/20 伤与冲击波，地面定身 1.2s + 3s 免疫；Boss 与尖刺/水面等危险地面自动拒捕）。悬停 0.4s 窗口内队友**下劈命中**可触发**下劈追击**：自身高跳弹起并令飞怪立即 2 倍伤害坠击 + 4u 冲击波 + 2.0s 定身。 |
| **协同格挡与双人完美格挡**<br>Co-op Guard & Dual Perfect Parry | **基础协同格挡**：近战拼刀（`NailClash`）<br>**联结格挡**：交叉丝线期间近战拼刀<br>**双人完美格挡**：0.30s 内两人拼刀同一敌人 | **基础格挡**：为 6u 内清晰视线的最近队友挂 **0.8s** 护盾，挡下一次真实近战攻击，**不耗灵丝**。<br>**交叉丝线联结格挡**：优先守护血量更低的一方（**1.0s**，2s 冷却），仅真正挡伤时双方各耗 **1 丝**；自身无敌动作（暗影冲刺/闪避/下劈无敌帧）不会误消耗护盾。<br>**双人完美格挡**：触发金丝爆发与铃音，双方各回 **+1 丝**，并由战斗权威立刻对目标追加一次普攻倍率反击。 |

---

### 4. 九项双人灵丝组合技

> 全部双人组合技的敌怪伤害均通过 `SilkConnect` 权威战斗接口结算，双端血量严格一致且计入 `F1` 伤害榜。

| 组合技 | 双方技能与配合方式 | 核心效果 |
|---|---|---|
| **双生蚕茧**<br>Twin Cocoon | 双方靠近并重叠施放 **`缚丝回血（Bind）`** | 同步完成回血后共享一次性防护茧盾，超出上限的血量转为蓝血护盾（与单人无敌帧兼容，不误耗盾）。 |
| **双生风暴 / 风暴走廊**<br>Twin Storm / Corridor | 双方同时施放 **`丝刃风暴（Thread Storm）`** | 距离较近触发**双生风暴**（聚合范围持续绞杀）；间距 `> 6u` 触发**风暴走廊**（双风眼间拉起高速丝幕贯穿伤敌）。 |
| **残丝接续（回响风暴）**<br>Storm Echo | 一方施放 **`丝刃风暴`** 结束后的 **0.8s** 残丝窗口内，队友施放风暴 / 穿云 / 螺旋矛 | 无需绝对同帧，可借队友残留风眼顺势接续触发回响版双人组合技。 |
| **穿云破阵**<br>Pierce | 一方施放 **`丝刃风暴`** + 另一方用 **`丝刃冲刺（Sharpdart）`** 穿风而过 | 冲刺获得加速并拉出裂隙轨迹，穿透风眼斩击路径上的敌人并触发回旋追加伤害。 |
| **贯天螺旋矛**<br>Spiral Lance | 一方施放 **`丝刃风暴`** + 另一方用 **`灵丝长矛（Silkspear）`** 穿过风眼 | 长矛吸收风暴化为自动微调索敌的钻刺螺旋矛，命中后多段钻击并穿透沿途目标。 |
| **风暴共御**<br>Storm Guard | 一方施放 **`丝刃风暴`** + 另一方施放 **`十字绣（Cross Stitch）`** 架势 | 延长十字绣架势窗口并共享近战格挡保护；一旦成功招架敌方近战，触发瞬移反击与三连斩追击。 |
| **万象归墟**<br>Rune Surge | 一方施放 **`丝刃风暴`** + 另一方施放 **`符文之怒（Rune Rage）`** | 收集符文爆点并在风眼汇聚六符轮盘，蓄能结束后向外引爆大范围奥术波动高额伤敌。 |
| **双面绣**<br>Double Stitch | 一方施放 **`丝刃风暴`** + 另一方施放 **`苍白之钉（Pale Nails）`** 命中敌人 | 在风眼与苍白之钉夹击角度触发双面镜像连斩（3 段追击伤害）。 |
| **天罗地网 / 联结织网**<br>Silk Web / Linked Web | **天罗地网**：0.5s 内双方同时施放灵丝技（如双 `灵丝长矛`）<br>**联结织网**：**交叉丝线**状态下任意一方施放灵丝技 | 在双方之间展开高张力灵丝网，持续割伤触网敌怪；非 Boss 飞怪亦可被丝网触发缠翅坠地（上限 5 只）。 |
| **断弦斩**<br>Sever | **交叉丝线**状态下，双方**背向同时冲刺（`Dash`）** | 绷断双人丝线并沿丝线轨迹瞬间爆发高额 **15 点** 权威斩击伤害（4s 冷却）。 |

---

### 5. 联机常见问题与防卡死说明

- **为什么 Boss 战里按牵引或背负没反应？**：牵引（Tether）与背负（Carry）在 Boss 战及锁门遭遇战期间会按设计自动停用，避免战斗中误抓或拉扯失控；交叉丝线、协同格挡、双人完美格挡、援助回血、借力跳跃与全部双人灵丝组合技在 Boss 战中均可正常使用。
- **中途切房、倒地或断线会卡死吗？**：背负、牵引、风暴共御、缠翅悬停过程中若任一方突然切场景、倒地或断线，另一方会自动解除输入锁定、恢复角色显隐与动画帧率、释放被定身的飞行怪并清除残余特效；断线重连后可直接继续使用全部合作动作。
- **为什么房间里有些队友没法互动？**：请按 `F8` 进入「合作玩法拓展包」查看顶部状态横幅——仅当房主与队友均安装了相同协议版本（`v4`）的拓展包且总开关开启时启用；未安装拓展包的队友会自动平滑降级，不影响普通 `SilkConnect` 联机。

## 构建、测试与独立发包

需要先构建包含 `SilkConnect.Api` 的 `SilkConnect.dll`（`>= 0.2.5`，默认从平级目录 `../SilkConnect/src/SilkConnect/bin/Release/netstandard2.1/SilkConnect.dll` 解析，也可通过 `-SilkConnectDll` 指定）：

```powershell
# Release 构建（插件 + 一键安装器）+ 规则单测
pwsh -NoProfile -File scripts/Build.ps1

# 一键安装器全路径自动化验证（版本拦截、下载引导、更新、回滚与卸载）
pwsh -NoProfile -File scripts/Test-Installer.ps1

# 打包独立发布 ZIP（含一键安装器、SHA256SUMS、RELEASE-MANIFEST、LICENSE 与上游 LGPL-2.1 副本）
pwsh -NoProfile -File scripts/Package-CoopActions.ps1 -Version 0.1.0 -Channel release -Overwrite

# 双端 / 三端可见联机烟雾测试（复用 SilkConnect 隔离槽位，默认静音按 F7 切换音频）
pwsh -NoProfile -File scripts/Test-CoopActionsSmoke.ps1 -Mode Both
pwsh -NoProfile -File scripts/Test-CoopActionsThreeClient.ps1 -Mode AllThree
pwsh -NoProfile -File scripts/Test-CoopActionsThreeClient.ps1 -Mode MixedVanillaThird
```

## 开源许可与致谢

- 本项目整体按 **GNU GPL v3.0** 开源（见 [LICENSE](LICENSE)）。
- 移植与改编自 [JadeWithinInk/SSMP](https://github.com/JadeWithinInk/SSMP) 的代码保留原作者版权与 `LGPL-2.1-or-later` 许可副本（见 [docs/licenses/JADEWITHININK-SSMP-LGPL-2.1.txt](docs/licenses/JADEWITHININK-SSMP-LGPL-2.1.txt)）及文件级来源注释。
- 致谢：**JadeWithinInk**（合作动作与双人灵丝组合技设计与实现）、**Candy-649**（SSMP 联机协作分支）、**Extremelyd1**（原版 SSMP）。
