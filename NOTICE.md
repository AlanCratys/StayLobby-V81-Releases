# Credits and provenance

Copyright (c) 2026 ALAN_TEAM for the V81 implementation. Licensed under GNU GPL version 3 only, without warranty. Keep LICENSE, the attribution below and the matching source link with redistributed binaries.

本版 V81 实现按 GPL-3.0-only 分发，不提供担保。原作署名归初夏（chuxiaaaa）。请随包保留许可全文、原作署名和对应版本源码链接。

Original StayLobby contributor: [chuxia (初夏, GitHub: chuxiaaaa)](https://github.com/chuxiaaaa/).

LobbyControl by mattymatty is an optional compatibility target. Its join queue and lobby behavior informed the feature requirements. We inspected the installed 2.6.0 assembly to understand the approval and queue integration points. StayLobby implements its own standalone admission scheduler. When LobbyControl is present, LobbyControl manages its queue and StayLobby applies per-request spectator checks through LobbyControlAdapter. The package does not include LobbyControl.

AI-assisted tools were used for code, testing, documentation and icon generation.

ALAN_TEAM contributed the V81 adaptation and optimizations. The GPL-3.0-only license in this package covers the current V81 implementation and package icon. The original StayLobby archive served as a behavior reference. The original archive, original binary, game assemblies, BepInEx, Steamworks, and Harmony are not redistributed.

## 1.2.1 · 2026-12-26

ALAN_TEAM added opt-in suit-rack visibility protection (`HideExtraSuitsForUnverifiedClients`, default off) with normalized `More_Suits` manifest matching and `1.2.0` backward compatibility, added monotonic ship save capacity unlock (`ShipItemSaveLimit`, default `5000`, `45` for vanilla), fixed cross-session `WorldSync` channel registration, consolidated network hardening and multi-checkpoint join synchronization, improved `LobbyControl` / `LobbyCompatibility` / `LethalPerformance` interop, and replaced AppDomain scans with direct assembly lookups.

对应修改包括新增默认关闭的 `More_Suits` 额外衣架隐藏保护开关与规范化清单匹配（双向兼容 `1.2.0`）、零冲突解锁飞船 45 废料存档上限（`ShipItemSaveLimit`）、修复 `WorldSync` 跨会话陈旧注册、合入网络与多阶段入房同步加固、强化 `LobbyControl` / `LobbyCompatibility` / `LethalPerformance` 兼容以及 O(1) 反射查找优化。

Corresponding source for 1.2.1 (free download via Code → Download ZIP)
https://github.com/AlanCratys/StayLobby-V81-Releases/tree/v1.2.1
