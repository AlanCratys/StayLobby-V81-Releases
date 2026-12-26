# 1.2.1

## 中文

- 修复 `More_Suits` 客机看不到额外衣架皮肤与换装同步的问题：新增 `[Lobby] HideExtraSuitsForUnverifiedClients` 独立开关（默认 `false`），默认不再对未装 `StayLobby` 的 `More_Suits` 队友隐藏衣架，关闭时自动恢复已挂可见性过滤；规范化 `SuitManifest` 哈希（按 `moresuits/` 内部相对路径排序并忽略非索引视觉配置与插件目录名差异），并通过 `ALAN_SL_C2` 能力协商与双哈希比对保持与 `1.2.0` 房主/客机的双向向下兼容。
- 新增零冲突飞船物品/废料存档上限解锁（`[Lobby] ShipItemSaveLimit`，默认 `5000`，范围 `45–5000`，设为 `45` 恢复原版）：只升不降提升 `StartOfRound.maxShipItemCapacity`，无需 Transpile `SaveItemsInShip`，与常见飞船/修复模组零冲突，独立模式亦可完整保留 45 件以上废料存档。
- 修复 `WorldSync` 通道跨会话陈旧注册标记问题，避免主菜单连房失败后下一局世界同步与语音/轨道同步失效。
- 合入并固化网络与入房同步加固：清理已销毁的 `NetworkObject.m_CachedParent` 假空引用、为 `HandleConnectionApproval` 异常兜底断连、模组星球（`DawnLib` / `LLL`）中途观战前置友好提示、独立模式扩大解锁物同步包上限（512 MB）与废料同步上限（5000）、修复稀疏槽位存活循环与房主离房自动断开、新增多校验点入房队列（补齐 V81 0 参/2 参 `SyncAllPlayerLevelsServerRpc` 双重载）与可配 `JoinTimeoutSeconds`（10–120 秒），以及轨道复用槽位状态重置。
- 强化跨模组兼容（`LobbyControl` / `LobbyCompatibility` / `LethalPerformance`）：为 `LobbyControl` 桥接 V81 0 参检查点与中途观战同步检查点；同步 `LobbyCompatibility` 的 `_joinable` 元数据并保留原版屏蔽；动态过渡期间统一返回中文过渡提示同时保留手动关房与第三方拒绝原因；迁移过时 `FindObject(s)OfType` 调用并将反射探测优化为 O(1) 目标程序集直查；更新 `ALAN_TEAM` 统一系列 `V81.09` 图标。

## English

- Fixed `More_Suits` clients missing extra suit racks and suit sync: added opt-in `[Lobby] HideExtraSuitsForUnverifiedClients` (default `false`) with live restore when disabled, normalized `SuitManifest` hashing independent of mod-manager folder layout, traversal order, and visual-only config options, and added `ALAN_SL_C2` negotiation with dual-hash matching for bidirectional backward compatibility with `1.2.0` hosts and clients.
- Added zero-conflict ship item/scrap save limit unlock (`[Lobby] ShipItemSaveLimit`, default `5000`, range `45–5000`, set `45` for vanilla): monotonically raises `StartOfRound.maxShipItemCapacity` without transpiling `SaveItemsInShip`, avoiding conflicts with ship/fix mods and preserving >45 ship items in standalone mode.
- Fixed stale `WorldSync` channel registration across failed/restarted sessions by tracking the active `CustomMessagingManager` instance and resetting on `SetInstanceValuesBackToDefault`.
- Consolidated network and join-sync hardening: fake-null `NetworkObject.m_CachedParent` cleanup, `HandleConnectionApproval` exception loop guard, mod-moon (`DawnLib`/`LLL`) late-join pre-check, expanded unlockables buffer & scrap sync cap in standalone mode, sparse-slot alive loop fix, host-leave disconnect, multi-checkpoint join queue (hooking both 0-arg and 2-arg `HUDManager.SyncAllPlayerLevelsServerRpc`) with configurable `JoinTimeoutSeconds` (10–120s), and orbit slot state reset (preserving held-item weight).
- Enhanced modpack interop (`LobbyControl` / `LobbyCompatibility` / `LethalPerformance`): bridged V81's 0-arg `SyncAllPlayerLevelsServerRpc()` and mid-round observer `WorldSync` completion into `LobbyControl` checkpoints, synchronized `LobbyCompatibility`'s `_joinable` metadata while preserving its `joinable=false` vanilla shield, kept manual closes and third-party refusal reasons intact, replaced deprecated `FindObject(s)OfType` calls and AppDomain scans with O(1) lookups, and updated to the `ALAN_TEAM` `V81.09` series icon.

# 1.2.0

- 中途观战增加分段状态补发、回执与有限重试，修正室内外环境、雷达显示和回轨状态。中途观战仍默认关闭。
- 新端协商额外衣架可见性，旧房主保留原有连接格式。改善安装端断线后的语音播放池处理，等待语音身份与播放对象就绪后重新绑定。
- 房主向支持的客机补发观战者语音身份，离房时提前解除对应绑定。调整排队等待时间，兼容 LobbyControl。
- Late spectators receive round state with acknowledgements and bounded retries. Improved indoor and outdoor lighting, radar and return to orbit. Late spectating remains opt-in.
- New peers negotiate extra suit rack visibility and retain the legacy format for older hosts. Installed clients skip released voice pool entries and recheck bindings when playback becomes available.
- Hosts resend spectator voice identities to compatible clients. Clients release matching trackers on disconnect. Queue timeouts now account for LobbyControl.

# 1.1.1

- 修复起飞中途有玩家尝试加入导致本局永久卡结算的问题：当迟到客机在到达阶段被拒绝时，同步回滚已连接人数计数并立即清理入房队列，消除结算等待死锁与 30 秒同步超时。
- 强化动态过渡期间的禁入保护：在降落加载、拉杆起飞、午夜/团灭自动返航、星球跃迁与开除过场期间立即关闭 Steam 大厅入口、拒绝排队等待请求并拦截迟到连接，不影响船员拉杆逃生。
- 修复观战者在飞船刚起飞时卡加载超时断线、首日轨道状态跟踪与跨局状态残留，以及混装模式回轨补发名单异常恢复问题。与 1.1.0 客机保持协议互通。
- Fixed a settlement deadlock when a late player arrived during takeoff by rolling back the server's connected-player counter and clearing join queue entries immediately upon arrival rejection.
- Blocked joins across all dynamic transitions (landing, manual takeoff, midnight/wipe auto-leave, planet travel, and fired cutscenes), immediately closing Steam joinability and rejecting waiting queue entries without blocking the ship lever.
- Fixed observer loading timeout races during takeoff, Day-1 orbit tracking and cross-session state resets, and mixed-lobby orbit roster retry safety. Remains wire-compatible with 1.1.0 clients.

# 1.1.0

- 修复降落后大厅人数可能只剩房主的问题。房主和浏览者更新后，刷新列表即可查看实际占位人数，房名保留原有阶段标记。
- 新版队友在兼容房间降落时保留 Steam 大厅成员身份。混装时，旧版浏览者仍可能少算人数。
- Fixed undercounting after landing. Update both host and browser and refresh the lobby list to see occupied slots. Older browsers can still undercount mixed groups.

# 1.0.1

- 精简安装包，源码和构建工具移至 GitHub。游戏功能和配置保持不变。
- Smaller install. Source and build tools are on GitHub. Gameplay and settings are unchanged.

# 更新日志 / Changelog

## 1.0.0 · 首次发布

- 降落后保留 Steam 大厅，房名前会显示 `[已降落]` 或 `[结算中]`。回到轨道后，房间重新开放。
- 新增中途观战（实验性，默认关闭）。房主开启后，装了 StayLobby 的朋友可以在飞船降落后加入观战，回到轨道就能一起玩。原本就在船上的队友不用装。
- 如果队里有原版玩家，大家在观战期间都听不到中途加入者的游戏语音。
- 修复了观战时画面被遮住、抓取提示不消失，以及使用 LobbyControl 排队时可能掉线的问题。
- 开启中途观战后，房主会自动记录详细日志，方便排查问题。
