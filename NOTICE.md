# Credits and provenance

Original StayLobby contributor: [chuxia (初夏, GitHub: chuxiaaaa)](https://github.com/chuxiaaaa/).

LobbyControl by mattymatty is an optional compatibility target. Its join queue and lobby behavior informed the feature requirements. We inspected the installed 2.6.0 assembly to understand the approval and queue integration points. StayLobby implements its own standalone admission scheduler. When LobbyControl is present, LobbyControl manages its queue and StayLobby applies per-request spectator checks through LobbyControlAdapter. The package does not include LobbyControl.

AI-assisted tools were used for code, testing, documentation and icon generation.

ALAN_TEAM contributed the V81 adaptation and optimizations. The GPL-3.0-only license in this package covers the current V81 implementation and package icon. The original StayLobby archive served as a behavior reference. The original archive, original binary, game assemblies, BepInEx, Steamworks, and Harmony are not redistributed.

Corresponding source for 1.0.1 (free download via Code → Download ZIP)
https://github.com/AlanCratys/StayLobby-V81-Releases/tree/v1.0.1
