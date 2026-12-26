# StayLobby · 致命公司 V81

飞船降落后，房主可以保留 Steam 大厅。朋友能看到房间当前处于 **[已降落]** 或 **[结算中]**，回到轨道后就能加入下一局。仅好友房仍然只对好友开放。

**默认只需房主安装。** 飞船降落后，后来者默认不能进入本局；在**降落、起飞、午夜/团灭自动返航、星球跃迁与结算过场**等动态途中会立即禁止加入并关闭入口，避免卡结算或同步异常。入房请求到达房主时，房主可向对方显示星球、存活人数和游戏内时间。大厅已满、版本不符或 Steam 连接失败时，仍可能看到游戏原有提示。

## 降落后的人数

房主和查看列表的玩家都更新到 1.1.0 及以上版本后，刷新大厅即可在人数栏查看实际占位。例如两名船员都在船上，十人房显示 `2 / 10`。阵亡船员和中途观战者仍占位，排队者不占位。入房提示里的存活比例只统计船员。

新版队友降落时会留在兼容的 Steam 大厅。原版或旧版浏览者只看到 Steam 成员数，混装时仍可能偏低。房名只显示阶段。

## 中途观战（实验性，默认关闭）

**只需房主和想中途加入的朋友安装 StayLobby（建议双方使用 1.2.1）。** 已经在船上的队友可以继续玩原版。房主在配置文件的 `[Lobby]` 下将 `EnableLateJoin` 设为 `true`，保留默认的 `AllowMixedLobby = true` 即可。中途加入的朋友无需改设置。开启后，房主会自动记录详细调试日志。兼容端之间会同步观战者语音标识、槽位和连接编号用于绑定，不在该消息内传录音。分享日志前请先脱敏。

- **什么时候能加入？** 飞船完全降落后，只要还有船员存活、房间有空位，朋友就能在起飞前加入观战。拉杆起飞、午夜/团灭自动返航、降落加载、轨道跃迁与过场期间均禁止加入。观战会占一个名额，回到轨道后才能操控角色。
- **谁能听到观战者说话？** 如果大家都装了 StayLobby，阵亡队友可以和观战者聊天，存活队友看不到也听不到观战者。如果队里有原版玩家，观战者的游戏麦克风会暂时静音，阵亡队友也听不到他们。
- **原版队友什么时候能看到新人？** 回到轨道后，游戏内的船员名单才会更新。Steam 成员列表可能提前显示新人。
- 关闭中途观战只需将 `EnableLateJoin` 改回 `false`。保留大厅和回轨入房仍正常启用。

**测试范围**　V81 本机六实例 LAN 模拟大厅覆盖三名观战者排队、断线重连、团灭计罚与次日自动返航。测试中有一名常驻队友仅装 MoreCompany。未验证公网 Steam、真人通话或完全无模组的客机。第三方观战面板可能把观战者列为阵亡。建议先使用原版星球，不要同时启用其他中途入房模组。

### 中途加入后会同步什么？

- 先由游戏建立连接和分配槽位，再由 StayLobby 补齐本局状态。新端检查分段回执，缺失时有限重试。切换星球或离开本局后，旧回执失效。
- 装有 `More_Suits` 时，默认不再隐藏额外衣架皮肤（确保未装本 Mod 但装了 `More_Suits` 的队友也能正常看到与换装）。仅当房主明确要带完全未装 `More_Suits` 的纯原版路人时，可开启 `[Lobby] HideExtraSuitsForUnverifiedClients = true`；开启后按规范化服装清单（与安装器目录名及无关视觉选项解耦）向匹配客机开放额外衣架。旧房主仍使用原有入房标记。
- 安装端在语音播放对象就绪时重新检查绑定。仅装 MoreCompany 的队友仍可能在其他人离开后遇到原版语音对象报错。房主无法修补其他电脑的本地播放池。

## 安装与配置

安装 BepInExPack。使用 Gale 或 r2modman 导入安装包，或将 `plugins/StayLobby/StayLobby.dll` 放到配置档的 `BepInEx/plugins/StayLobby/`。确保只加载一份 StayLobby。

首次启动后，退出游戏并编辑 `BepInEx/config/ALAN_TEAM.StayLobby.cfg`，保存后重启。**升级会保留原有设置。**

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
| Lobby | HideExtraSuitsForUnverifiedClients | 默认关闭。开启后在装有 `More_Suits` 时仅对清单一致的兼容端显示额外衣架，防纯原版无服装客机越界报错 |
| Lobby | ShipItemSaveLimit | 默认 `5000`（范围 `45–5000`）。只升不降解锁飞船物品/废料存档上限（原版为 `45`，设为 `45` 保持原版），不压低其他模组设定的更高上限 |
| Lobby | ShowLobbyStatus | 在房名前显示当前阶段 |
| Lobby | ShowJoinDetails | 入房受限时提示星球、存活人数和时间 |
| Lobby | ShowJoinNotifications | 独立模式下仅向房主显示入房、排队和拒绝提示 |
| Standalone | EnableQueue | 依次处理入房请求 |
| Standalone | WaitForSync | 新船员同步完成后才允许拉杆降落 |
| Standalone | EnableInvites | 恢复降落及回轨后的好友邀请按钮 |
| Standalone | JoinTimeoutSeconds | 独立模式下单名玩家排队与多阶段同步超时时间（默认 30 秒，范围 10–120 秒） |

使用 LobbyControl 时，排队、同步等待、邀请和入房提示由它管理。

## English

Keep your Steam lobby visible after landing, show occupied slots in the lobby browser (1.1.0+), automatically block joins during dynamic transitions (landing, takeoff, auto-leave, planet travel, and cutscenes), unlock the vanilla 45-item ship save limit (`[Lobby] ShipItemSaveLimit`, default `5000`, set `45` for vanilla), and reopen the room upon returning to orbit. Only the host needs StayLobby for default features. Friends-only lobbies stay private.

**Experimental late spectating is off by default.** Only the host and friends joining after landing need StayLobby (1.2.1 recommended on both ends). Crew already aboard can play vanilla. Set `EnableLateJoin = true` under `[Lobby]` and keep `AllowMixedLobby = true`. Spectators take up a slot and become playable in orbit. In mixed lobbies, spectators cannot transmit in-game voice, even to dead crew. Vanilla players receive the updated roster in orbit.

After the game assigns a slot, StayLobby fills in missing round state. New peers acknowledge snapshot sections and retry missing data a limited number of times. With `More_Suits`, extra suit racks remain visible by default so teammates running `More_Suits` without StayLobby can still see and sync suits; hosts inviting strictly unmodded vanilla peers can opt into `[Lobby] HideExtraSuitsForUnverifiedClients = true`, which matches normalized suit manifests independent of mod-manager folder layout. Older hosts receive the legacy join marker.

Six local V81 instances simulated a lobby over LAN, including three queued spectators, reconnects, wipe penalties and next-day auto-departure. One crew client ran only MoreCompany alongside the test harness. Public Steam sessions, live microphones and fully unmodded clients remain unverified.

StayLobby checks native voice bindings when playback becomes available. Clients running only MoreCompany can still log vanilla voice pool errors after disconnects. Installing StayLobby on the host cannot patch another computer's playback pool.

Voice binding messages include the spectator’s voice identifier, slot and connection ID. They carry no recorded speech. Review session identifiers in debug logs before sharing. See NOTICE.md.

Enabling late spectating automatically turns on local debug logs in `BepInEx/LogOutput.log`. Turning it off restores the manual `EnableDebugLogging` preference (`false` by default). Existing settings survive upgrades.

## 灵感来源与致谢 / Inspiration & Credits

- 感谢原版 StayLobby 初始贡献者 [初夏（chuxia / chuxiaaaa）](https://github.com/chuxiaaaa/)。
- 感谢 mattymatty 的 LobbyControl 为入房排队与兼容设计提供参考。
- ALAN_TEAM 负责 V81 适配与优化。开发、测试、图标设计和文档编写使用了 AI 辅助工具。

来源与授权见 `NOTICE.md` 和 `LICENSE`。AI-assisted development, testing, icon design and documentation.

[完整对应源码与构建说明 · Corresponding source and build files · v1.2.1](https://github.com/AlanCratys/StayLobby-V81-Releases/tree/v1.2.1)
