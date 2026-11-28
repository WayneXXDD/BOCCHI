# BOCCHI · Wayne 胡蘿蔔尋路修正版

本 fork 以 KanoNoUta 3.6.3 為底，只將北島胡蘿蔔巡路與防卡處理接回現有架構。原介面與設定類別保持相容，命令仍為 `/bocchi`。

## 3.6.3.6 道具使用與移動時序

- Fortune Carrot 會等待下坐騎後的動作硬直結束，再確認施放或道具消耗；沒有成功時最多重試三次。
- 正常繞路以實際位移判斷進展，避免因為暫時遠離目標就被判定卡住。
- 行走途中反擊後接回原點位及順序，不重建整條巡路或重做當前行走段之前的傳送；死亡後仍從復活地重排。
- 設定與指令保留，自動化檢查不能取代遊戲內時序測試。

## 3.6.3.5 入口繞行與反擊

- 北島西側胡蘿蔔（回報約 X 2.4、Y 35.6）新增必經入口 **X 3.5、Y 34.9**，從原本 **X 2.9、Y 35.9** 的卡點先繞到入口。既有原版採集點位保留；這一小區內的實際觀測點也會走相同入口，已在胡蘿蔔旁邊則不會再走出去。
- 找胡蘿蔔時被野怪拉入戰鬥，會先暫停路線，選中正在攻擊自己的怪，沿用 BOCCHI 設定的戰鬥 AI。若有使用 PromeRotation，會在需要時啟用循環並保持 AutoPull 關閉。
- 戰鬥結束後續跑未完成的胡蘿蔔；停止會取消續跑，死亡仍沿用復活後恢復的處理。
- 此修正限定北島胡蘿蔔搜尋；指令、設定與其他模式維持相容。入口與戰鬥流程仍需遊戲內實測。

## 3.6.3.3 範圍與交接檢查

- FATE／CE、魔法罐、刷怪、一般寶箱的核心流程、指令、設定與介面沿用原版。
- 胡蘿蔔停止後，自動模式等待它的舊尋路清理完成再接手；清理超過三秒會還原原移動權限並停止胡蘿蔔獵手，可手動重試。
- 共用 Hunter 保留其他獵手原有預設處理；新增真實模組導航所有權、正常交接與逾時的隔離檢查。
- 插件仍會新增首次設定備份，並使用國際服 API 15 的等值語言列舉處理。這些是胡蘿蔔檔案以外的相容性調整，沒有新增其他模式的選項或重設使用者設定。
- 自動化檢查不能取代遊戲內地形與時序驗證。

## 3.6.3.2 審查修正

- 修正死亡自動回城會清除胡蘿蔔續跑狀態，以及新處理器略過上坐騎的問題。
- 取消仍在計算的舊路線，等待排空後再移動，避免停止後舊路線重新出現。
- 備份寫入失敗僅記錄警告，繼續讀取原設定；首次移植備份仍保留在下方的 3.6.3.1 目錄。
- 加入死亡清理、延遲尋路完成、手動停止、移動權限還原及上游全部點位的檢查。
- 遊戲內地形仍需實測，不能將編譯與離線測試視為卡牆問題已全部排除。

## 3.6.3.1

- 北島依中部 → 西部 → 西北 → 東北巡查，內建原版 4.3.0.0 的 25 個基礎點位，仍接受額外觀測點。
- 卡住後側移、重尋路；必要時經營地／水晶重試，最後跳過走不到的點。
- 北島胡蘿蔔行走使用 vnavmesh 原始完整路線，避開舊折線避怪改寫；這個模式不保證繞開普通怪。
- 同處最多五次脫困跳躍，失敗暫停該段導航；死亡後重排剩餘點位。
- 首次載入將設定與胡蘿蔔點位快取備份至 `pluginConfigs/BOCCHI/backups/wayne-carrot-3.6.3.1/`，不重設開關、介面或其他模式。

從原版切換時，解除安裝舊插件並保留設定，再從自己的 DalamudPlugins 庫安裝本版。兩版的 InternalName 都是 BOCCHI，請選擇你自己倉庫的來源。

本版使用國際服 Dalamud API 15 做編譯驗證。首次遊戲內測試請觀察原本卡點；沒有保證所有地形都可由 vnavmesh 通過。

## Attribution

Base: [KanoNoUta/BOCCHI](https://github.com/KanoNoUta/BOCCHI), 3.6.3. Carrot region order, locations, special approach, stuck-watch policy and jump budget adapted from [OhKannaDuh/BOCCHI 4.3.0.0](https://github.com/OhKannaDuh/BOCCHI/tree/4.3.0.0). All original notices and the AGPL-3.0-or-later license remain applicable. The original maintainer documentation follows.

---

<p align="center">
  <img src="assets/icon.png" width="128" alt="BOCCHI">
</p>

<h1 align="center">BOCCHI · 新月岛综合辅助</h1>

<p align="center">
  国服维护版，适配国服 7.55 新月岛南部与北部
</p>

<p align="center">
  <a href="CHANGELOG.md"><img alt="版本" src="https://img.shields.io/badge/dynamic/json?url=https%3A%2F%2Fraw.githubusercontent.com%2FKanoNoUta%2FDalamudPlugins%2Fmain%2Fpluginmaster.json&query=%24%5B%3F(%40.InternalName%3D%3D'BOCCHI')%5D.AssemblyVersion&label=%E7%89%88%E6%9C%AC&color=ff7aa8"></a>
  <img alt="国服 7.55" src="https://img.shields.io/badge/%E5%9B%BD%E6%9C%8D-7.55-4c8bf5">
  <img alt="Dalamud" src="https://img.shields.io/badge/Dalamud-CN-7a5cff">
  <a href="LICENSE.md"><img alt="License" src="https://img.shields.io/github/license/KanoNoUta/BOCCHI?color=999"></a>
</p>

---

## 安装

1. 在游戏里打开卫月设置（`/xlsettings`）→ **测试版** → **自定义插件仓库**。
2. 添加下面这个地址并保存：

   ```text
   https://raw.githubusercontent.com/KanoNoUta/DalamudPlugins/main/pluginmaster.json
   ```

3. 打开插件安装器（`/xlplugins`），搜索 **BOCCHI** 安装。
4. 进入新月岛后用 `/bocchi` 打开主界面，`/bocchicfg` 打开设置。

> [!NOTE]
> 寻路和传送需要 **vnavmesh** 与 **Lifestream**；自动战斗可配合 **PromeRotation** 以及 **BossMod** / **BossMod Reborn** 的 AI。

## 功能一览

<table>
<tr>
<td width="50%" valign="top">

### 🗺️ 信息面板
- FATE / CE 面板：奖励（魂晶、图鉴、碎晶）、进度和预计完成时间
- 一键传送、上坐骑并寻路到 FATE / CE
- 两歧塔事件计时、进度和陷阱记录
- 金币、银币、经验每小时统计，可选 5 分钟趋势图
- 魔法罐刷新计时与倒计时

</td>
<td width="50%" valign="top">

### 💰 寻宝
- 宝箱、胡萝卜雷达与连线
- 宝箱猎人：自动规划路线、开箱，可暂停 / 继续 / 重新规划
- 南岛预设分区路线，可选起始区域；北岛动态安全路线
- 只开银箱、危险天气与夜间暂停、定时重放寻宝术
- 危险路段可选忍者隐遁

</td>
</tr>
<tr>
<td width="50%" valign="top">

### 🤖 自动运行
- 按距离和进度挑选 FATE / CE，途中可改去报名中的 CE
- 魔法罐蹲点、罐后宝箱、“罐子与寻宝”模式
- 活动间隙自动寻宝、营地空闲自动修理
- 两歧塔报名时自动去报名点
- 分诊复活模式、图鉴补全模式
- 副本轮换，即刻退本可选 Omni / XSZToolbox / DailyRoutines

</td>
<td width="50%" valign="top">

### ⚔️ 辅助职业与刷怪
- 南北岛所有辅助职业的自动增益与技能
- 刷怪：多个命名刷怪点、被打还手、为魔法罐和寻宝让位
- 回城、以太之光传送、冲刺赶路
- 手动放技能时停止寻路、回城传送后停下（只传送不走路）
- 更新日志窗口（`/bocchi changelog`）与日志查看器（`/bocchi logs`）

</td>
</tr>
</table>

## 常用指令

| 指令 | 作用 |
| --- | --- |
| `/bocchi` | 打开主界面 |
| `/bocchicfg` | 打开设置 |
| `/bocchi th` | 开关宝箱猎人 |
| `/bocchi changelog` | 查看本版本更新内容 |
| `/bocchi logs` | 打开日志窗口，反馈问题时可一键复制 |

## 更新日志

每个版本的改动见 [CHANGELOG.md](CHANGELOG.md)，更新后第一次加载插件也会自动弹出。

## 已知问题

- 北岛寻宝直接读取实时布局节点，没有预计算文件也能通过强制回城或以太之光恢复路线。胡萝卜坐标在发现后才会缓存，冷启动时需要先在游戏里靠近收集一次。
- 北岛两歧塔支持事件追踪和实时陷阱记录，但平台中心、半径和完整陷阱布局仍需游戏内采样；南岛的陷阱坐标不会套用到北岛。
- 魂晶物品 `51967`–`51974` 已在界面中支持，具体掉落来源仍待国服 7.55 实测确认。
- 新移植的功能大多未经游戏内实测，遇到问题请附上 `/bocchi logs` 里复制的日志反馈。

## 自行构建

```powershell
dotnet restore BOCCHI\BOCCHI.csproj --locked-mode
dotnet build BOCCHI\BOCCHI.csproj -c Release_CN -p:Platform=x64 --no-restore
dotnet run --project tests\BOCCHI.DataSmoke\BOCCHI.DataSmoke.csproj -c Release_CN -p:Platform=x64
```

## 致谢

- 原作者 [OhKannaDuh](https://github.com/OhKannaDuh/BOCCHI)，大部分新功能移植自上游 BOCCHI 4.2；喜欢的话可以去[支持原作者](https://ko-fi.com/I2I01E6IBC)
- 早期国服移植 [NiGuangOwO](https://github.com/NiGuangOwO/BOCCHI)
- 国服 7.55 适配与维护：KanoNoUta、岚玉棠
