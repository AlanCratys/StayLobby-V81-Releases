# StayLobby · 致命公司 V81

飞船降落后，房主可以保留 Steam 大厅。朋友能看到房间当前处于 **[已降落]** 或 **[结算中]**，回到轨道后就能加入下一局。仅好友房仍然只对好友开放。

**默认只需房主安装。** 飞船降落后，后来者默认不能进入本局。入房请求到达房主时，房主可向对方显示星球、存活人数和游戏内时间。大厅已满、版本不符或 Steam 连接失败时，仍可能看到游戏原有提示。

## 降落后的人数

房主和查看列表的玩家都更新到 1.1.0 后，刷新大厅即可在人数栏查看实际占位。例如两名船员都在船上，十人房显示 `2 / 10`。阵亡船员和中途观战者仍占位，排队者不占位。入房提示里的存活比例只统计船员。

新版队友降落时会留在兼容的 Steam 大厅。原版或旧版浏览者只看到 Steam 成员数，混装时仍可能偏低。房名只显示阶段。此更新已通过离线检查，Steam 多人实测待确认。

## 中途观战（实验性，默认关闭）

**只需房主和想中途加入的朋友安装 StayLobby。** 已经在船上的队友可以继续玩原版。房主在配置文件的 `[Lobby]` 下将 `EnableLateJoin` 设为 `true`，保留默认的 `AllowMixedLobby = true` 即可。中途加入的朋友无需改设置。开启后，房主会自动记录详细调试日志。

- **什么时候能加入？** 飞船完全降落后，只要还有船员存活、房间有空位，朋友就能在起飞前加入观战。观战会占一个名额，回到轨道后才能操控角色。
- **谁能听到观战者说话？** 如果大家都装了 StayLobby，阵亡队友可以和观战者聊天，存活队友看不到也听不到观战者。如果队里有原版玩家，观战者的游戏麦克风会暂时静音，阵亡队友也听不到他们。
- **原版队友什么时候能看到新人？** 回到轨道后，游戏内的船员名单才会更新。Steam 成员列表可能提前显示新人。
- 关闭中途观战只需将 `EnableLateJoin` 改回 `false`。保留大厅和回轨入房仍正常启用。

**测试范围**　V81 已验证房主降落、结算和回轨时的大厅状态。三人混装下的语音、监控、回轨交互和结算仍待独立账号实测。第三方观战面板可能把观战者列为阵亡。建议先使用原版星球，不要同时启用其他中途入房模组。

## 安装与配置

安装 BepInExPack。使用 Gale 或 r2modman 导入安装包，或将 `plugins/StayLobby/StayLobby.dll` 放到配置档的 `BepInEx/plugins/StayLobby/`。确保只加载一份 StayLobby。

首次启动后，退出游戏并编辑 `BepInEx/config/ALAN_TEAM.StayLobby.cfg`，保存后重启。**升级会保留原有设置。** 之前用过测试版的房主请检查以下两个开关。

```ini
[Lobby]
EnableLateJoin = false

[Debug]
EnableDebugLogging = false
```

| 中途观战 | 手动调试 | 本机详细日志 |
|---|---|---|
| 关闭 | 关闭 | 关闭 |
| 关闭 | 开启 | 开启 |
| 开启 | 任意 | 自动开启 |

自动调试不会改写手动开关。关闭中途观战后恢复手动设置。需要客机日志时，在对应客机开启 `EnableDebugLogging`。在 `BepInEx/LogOutput.log` 搜索 `[Debug]` 可查看入房审批、排队、观战同步、结算以及回轨时的名单更新。反馈问题时请附上相关片段，先隐去玩家身份信息。

### 其他房主选项

以下选项默认开启。独立模式下，同时只同步一名新玩家，另有最多三人排队，等待上限为 30 秒。

| 分组 | 选项 | 作用 |
|---|---|---|
| Lobby | AllowMixedLobby | 队里有原版玩家时，仍允许装了 StayLobby 的朋友中途观战。关闭后，有原版玩家在场就不能中途加入 |
| Lobby | ShowLobbyStatus | 在房名前显示当前阶段 |
| Lobby | ShowJoinDetails | 入房受限时提示星球、存活人数和时间 |
| Lobby | ShowJoinNotifications | 独立模式下仅向房主显示入房、排队和拒绝提示 |
| Standalone | EnableQueue | 依次处理入房请求 |
| Standalone | WaitForSync | 新船员同步完成后才允许拉杆降落 |
| Standalone | EnableInvites | 恢复降落及回轨后的好友邀请按钮 |

使用 LobbyControl 时，排队、同步等待、邀请和入房提示由它管理。LobbyControl 2.6.0、MoreCompany、AntiCheat 及观战模组的组合仍待验证。

## English

With 1.1.0 on the host and browser, refresh the list to see occupied slots, including dead players and late spectators. Older browsers may undercount mixed lobbies.

Keep your Steam lobby visible after landing and reopen it when the ship returns to orbit. Only the host needs StayLobby for the default features. Friends-only lobbies stay private.

**Experimental late spectating is off by default.** Only the host and friends joining after landing need StayLobby. Crew already aboard can play vanilla. The host sets `EnableLateJoin = true` under `[Lobby]` and leaves `AllowMixedLobby = true` at its default. Spectators take up a slot and can start playing when the ship returns to orbit. In mixed lobbies, spectators cannot transmit in-game voice, even to dead crew. Vanilla players receive the updated roster in orbit. Multiplayer compatibility testing is ongoing.

Enabling late spectating automatically turns on local debug logs in `BepInEx/LogOutput.log`. Turning it off restores the manual `EnableDebugLogging` preference, which defaults to `false`. Existing settings survive upgrades.

## 灵感来源与致谢 / Inspiration & Credits

- 感谢原版 StayLobby 初始贡献者 [初夏（chuxia / chuxiaaaa）](https://github.com/chuxiaaaa/)。
- 感谢 mattymatty 的 LobbyControl 为入房排队与兼容设计提供参考。
- ALAN_TEAM 负责 V81 适配与优化。开发、测试、图标设计和文档编写使用了 AI 辅助工具。

来源与授权见 `NOTICE.md` 和 `LICENSE`。AI-assisted development, testing, icon design and documentation.

[完整对应源码与构建说明 · Corresponding source and build files · v1.1.0](https://github.com/AlanCratys/StayLobby-V81-Releases/tree/v1.1.0)
