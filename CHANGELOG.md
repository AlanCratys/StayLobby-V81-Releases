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
