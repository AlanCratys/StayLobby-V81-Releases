# 离线构建与验证

使用 .NET 8 SDK、本机 Lethal Company V81 和 BepInEx 5。从本仓库根目录运行以下命令。

```powershell
dotnet build .\StayLobby.csproj -c Release
dotnet run --project .\tests\Smoke.csproj -c Release
```

默认读取本机 Steam 游戏与 Gale PURE 的 BepInEx 引用。可用 `-p:GameDir=...`、`-p:BepInExDir=...` 指向其他本机路径。构建输出为 `bin/Release/netstandard2.1/StayLobby.dll`。

本版为 1.2.1。源码标签为 v1.2.1。运行包只含主插件，VoiceOnly 为可选的独立工程。

本次复测时房主与客机都换用新 DLL。仅安装 BepInEx 和 StayLobby 的客机落地后加入，确认“等待船员”消失、抓取提示清除、视角跟随存活船员，回轨和第二局恢复操作。客机日志检查 `observer waiting`、`observer scene ready`、`spectator camera active` 和目标编号。独立房主核对 `host notice` 与弹窗，检查原版客机被拒、连续重试、排队、关闭 `ShowJoinNotifications` 和 LobbyControl 共存。

先用新配置核对 `[Debug] lateJoin=False`，降落后大厅可见、拒绝加入并记录 `denied`，回轨正常加入。关闭 `EnableDebugLogging` 后重启，确认仅保留常规启动和异常日志。以下观战测试需房主显式开启 `EnableLateJoin` 并恢复调试日志。

实机验收先让房主安装候选版，再用旧版和同版客机分别验证兼容性。房主启用 LobbyControl 2.6.0 排队时，确认启动日志出现 `LobbyControl queue patch ready`，依次检查 `spectator reserved`、`Enqueued`、`Resumed`、`spectator arrived` 和 `observers=`。两名船员落地，一人进设施，第三人加入，应自动观战并可切换目标。检查室内外画面、语音、存活计数、断线重入和多人观战。验证仅真实死亡产生罚款、最后一名船员死亡仍触发团灭、返航中拒绝加入、回轨恢复操作以及第二局正常。再用未安装的客机测试状态提示，检查满员、踢出、版本不符与 LobbyControl 排队。核对双方 LogOutput.log 的 `[StayLobby]` 和异常记录。

在独立测试配置档中停用 LobbyControl，确认日志 `standalone join queue ready`。两人同时加入，检查 `join queued`、`join resumed`、`join synced` 的顺序，等待时拉杆应取消，队首断线后下一位应继续。在落地和回轨后分别邀请好友，验证观战和正常入队，再开始第二局。启用 LobbyControl 后仅应出现 `LobbyControl queue patch ready` 模式日志。

三端复测时全员导入同一构建。让房主和一位客机存活，另一位带 MoreCompany 饰品的客机落地后加入并说话。检查两名活人看不到模型、饰品和名字，也听不到其语音。让一名船员阵亡，确认其能听见观战者，另一位活人仍听不到。验证断线换人、回轨和下一局的外观、语音以及原有静音设置。

混装复测使用本次构建的房主与观战者，加一名未安装 StayLobby 的原版客机。原版客机先在轨道加入，落地后观战者进入。检查原版侧无观战者模型、入房提示、声音、时钟跳变和存活数变化。测试第一位观战者断线、第二位复用空位、结算、回轨姓名和语音、次局正常行动。核对房主日志 `deferred crew visibility` 与 `published crew`。分别关闭 `EnableLateJoin`、`AllowMixedLobby` 验证拒绝范围。

## 中途加入快照回归

开启客机调试日志。新房主和新观战端分别检查 `sent round snapshot` 和 `applied round snapshot`，核对天气、设施供电、星球和船员数，并确认原有门快照仍到达。原版船员无需安装。旧版房主或旧版观战端仅走原有门快照，扩展数据需要两端都更新。

1. 在雾天与晴天各测一次。让一名原版船员留在设施、一名装版船员在室外，观战端加入后切换目标，再交换位置。对照 F4 和 Advanced，核对太阳、雾、室内亮度。分别在断电和通电后加入，等待入口生成完成后至少 6 秒再查一次供电和门锁。
2. 让第一名观战者回轨后参与下一局，再加入第二名观战者。检查第一名玩家的时间和雷达未重置，雷达切人仍有效。记录 GeneralImprovements 开关对照。再测同局连续两人观战、断线复用槽位。
3. 检查正常起飞和自动返航动画、结算与下一局。起飞时迟到的快照不得切回降落状态。分别使用旧房主配新客机和新房主配旧客机复测。

4. 让只装 MoreCompany 的船员在加入前进门并静止。比较主机与观战端世界坐标，三名船员的扩展快照含位置时 159 字节，不含时 123 字节。入口转身和走入走廊分别截图，区分门遮挡与补光。
5. GeneralImprovements 1.5.5 若在 Start 前找不到充电器，检查跳过充电器设置的日志和 DawnLib 设施注册。回轨后实际再降落一次，确认原观战端上报生成完成。单独核对充电器及扩展医疗站功能。

## 中途加入分项回归

- 在隔离联机环境让一名未装 StayLobby 的船员停留在设施内。记录房主的血量、蹲姿、伤势、雷达目标、门锁、废品网络对象 ID 与价格。中途加入者在完成观战初始化后请求 Round、Doors、Crew、Scrap 四组。检查两端的 serial、missing、snapshot complete 和 snapshot confirmed。门锁及废品的应用数应与发送数相等。
- 只在隔离助手中拦截一次主机 SendScrap。预期第一次只补 Scrap，完成后再核对 Doors、Crew、Scrap，Round 不得重复，重试达到四次时须报告未完成组。对比正常入场和故障入场的血量、价格与原版扫描节点。回轨或离线后旧包不得生效。
- 混装 More Suits 1.5.4 和仅 MoreCompany 客机时核对双方衣架数量及 UnlockableSuit.Update。未带 StayLobby 标记不能证明对方有相同服装包。另测无 More Suits、不同服装包和第三方自带可见性委托的房间。
- 与旧版本混装时，原有请求头和回复仍走原格式，不要求旧版返回分项回执。分别核对新主旧客、旧主新客。不要将一个测试服的实测结论外推到全部第三方模组。

## V81 客机语音对照

从本仓库根目录运行 `dotnet build VoiceOnly -c Release`。独立产物 `StayLobbyVoice.dll` 仅供 BepInEx 轻量客机选装，不添加入房标记，也不提供中途加入能力。完整 StayLobby 已内置同一修复，独立版检测到完整版时跳过加载。不要把它打进主包。

复测时让第四人降落后观战，回轨后断开一名原队员，再次降落。比较同一轻量客机安装前后的 Player.log，核对已释放的 Dissonance 播放对象不会参与绑定，并核对存活队员仍绑定到对应 VoicePlayer。单测普通断线、只查 BepInEx 日志、只确认没有异常堆栈都不足以验证。没有安装任何插件的客机无法运行这段本地修复。

## 六端验收

- 在隔离存档中启动 PURE 房主、PURE 客机和仅 MoreCompany 的客机。降落后同时接入 Advanced、Enhanced、仅 MoreCompany 与 StayLobby 三个观战端。最后一端不装 More Suits。所有测试端均可使用隔离助手。
- 对比房主侧排队、放行、到达与快照回执的连接编号。首轮三人须各自首次成功。断开两名观战者后重连，检查连接编号变化、槽位与存活数。比较降落期间和回轨后仅 MoreCompany 所见名单。
- 混装时核对每名存活队员的远端播放绑定，排除本机自身。回轨恢复后再次核对每名原观战者。实际听说权限需独立语音测试，不能仅凭没有 Voice B 报错判定。
- 三名观战者在场，三名船员全部死亡应自动回轨，结算只计三人。第二日一人中途加入，船员在船上自动返航，结算应为零死亡。另测两人死亡手动拉杆。
- 房主单独加入 LobbyControl 2.6.0 重复测试。LAN 模拟需覆盖 Steam 大厅状态、协议可见性及 NGO 等待时限检测。保留真实的排队、连接、原版死亡、回轨及快照处理。无图形实例只验状态和日志，不验画面。

## 打包

在项目目录运行 `python package.py`（Python 3.11+、tcli 0.2.4）。脚本构建 Release，以 `thunderstore.toml` 生成 ZIP，并校验清单版本、图标和 DLL 哈希。产物位于 `dist/`。
