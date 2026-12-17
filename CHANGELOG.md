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
