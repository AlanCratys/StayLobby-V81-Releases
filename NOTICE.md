# Credits and provenance

Copyright (c) 2026 ALAN_TEAM for the V81 implementation. Licensed under GNU GPL version 3 only, without warranty. Keep LICENSE, the attribution below and the matching source link with redistributed binaries.

本版 V81 实现按 GPL-3.0-only 分发，不提供担保。原作署名归初夏（chuxiaaaa）。请随包保留许可全文、原作署名和对应版本源码链接。

Original StayLobby contributor: [chuxia (初夏, GitHub: chuxiaaaa)](https://github.com/chuxiaaaa/).

LobbyControl by mattymatty is an optional compatibility target. Its join queue and lobby behavior informed the feature requirements. We inspected the installed 2.6.0 assembly to understand the approval and queue integration points. StayLobby implements its own standalone admission scheduler. When LobbyControl is present, LobbyControl manages its queue and StayLobby applies per-request spectator checks through LobbyControlAdapter. The package does not include LobbyControl.

AI-assisted tools were used for code, testing, documentation and icon generation.

ALAN_TEAM contributed the V81 adaptation and optimizations. The GPL-3.0-only license in this package covers the current V81 implementation and package icon. The original StayLobby archive served as a behavior reference. The original archive, original binary, game assemblies, BepInEx, Steamworks, and Harmony are not redistributed.

## 1.2.0 · 2026-12-20

ALAN_TEAM updated late-join state recovery, compatibility negotiation, admission timing, native voice bindings and spectator settlement. The client uses the game's voice identity to reconnect playback. Compatible peers can receive the spectator's voice identifier, owner and slot. These messages do not contain microphone audio. Detailed diagnostics include session identifiers and game state. Review logs before sharing.

对应修改包括中途观战状态补发、能力协商、排队、语音绑定与结算。兼容端会收到观战者的语音标识、连接编号和槽位，绑定消息不含录音。共享日志前请清除个人信息。

Corresponding source for 1.2.0 (free download via Code → Download ZIP)
https://github.com/AlanCratys/StayLobby-V81-Releases/tree/v1.2.0
