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

## 规划与当前状态

| 阶段 | 内容 | 状态 |
|---|---|---|
| **Phase 0** | 独立仓库脚手架、许可与三处来源声明、`SilkConnect.Api` 对接、独立通道能力协商与单边降级、`F8` 原生设置子页与房主规则锁定 | 已完成 |
| **Phase 1** | 纯玩家合作动作（互相碰针、合奏共鸣、救援茧蠕动与破茧演出、援助回血、借力跳跃、灵丝牵引、抓起与抛出队友） | 已实现（待真人联机手感调优） |
| **Phase 2** | 防御与丝线协作（交叉丝线与缠翅坠地、协同格挡与双人完美格挡、双生蚕茧） | 已实现（待真人联机手感调优） |
| **Phase 3** | 双人灵丝组合技（双生风暴与残丝接续、穿云破阵、贯天螺旋矛、风暴共御、万象归墟、双面绣、天罗地网、断弦斩） | 已实现（待真人联机手感调优） |
| **Phase 4** | `SilkConnect 0.2.5` & Silksong `1.1.33502` 适配、三端并发/混装/重连验证与独立 ZIP 发包脚本 | 已完成 |

## 构建、测试与独立发包

需要先构建包含 `SilkConnect.Api` 的 `SilkConnect.dll`（`>= 0.2.5`，默认从平级目录 `../SilkConnect/src/SilkConnect/bin/Release/netstandard2.1/SilkConnect.dll` 解析，也可通过 `-SilkConnectDll` 指定）：

```powershell
# Release 构建 + 规则单测
pwsh -NoProfile -File scripts/Build.ps1

# 打包独立发布 ZIP（含 SHA256SUMS、RELEASE-MANIFEST、LICENSE 与上游 LGPL-2.1 副本）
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
