# 离线构建与验证

使用 .NET 8 SDK、本机 Lethal Company V81 和 BepInEx 5。从工作区根目录运行：

```powershell
dotnet build .\StayLobby\StayLobby.csproj -c Release
dotnet run --project .\StayLobby\tests\Smoke.csproj -c Release
```

默认读取本机 Steam 游戏与 Gale PURE 的 BepInEx 引用。可用 `-p:GameDir=...`、`-p:BepInExDir=...` 指向其他本机路径。构建输出为 `bin/Release/netstandard2.1/StayLobby.dll`。

正式发布时再更新版本号。开发、修复和联机测试期间沿用当前版本，用 SHA-256 区分构建。

本次复测时房主与客机都换用新 DLL。仅安装 BepInEx 和 StayLobby 的客机落地后加入，确认“等待船员”消失、抓取提示清除、视角跟随存活船员，回轨和第二局恢复操作。客机日志检查 `observer waiting`、`observer scene ready`、`spectator camera active` 和目标编号。独立房主核对 `host notice` 与弹窗，检查原版客机被拒、连续重试、排队、关闭 `ShowJoinNotifications` 和 LobbyControl 共存。

新配置的 EnableLateJoin 与 EnableDebugLogging 均为 false，常规启动不应产生 StayLobby 的 [Debug] 行。仅开启 EnableLateJoin 后重启，核对 lateJoin=True、debug=True、manualDebug=False，以及审批、结算和回轨数据。关闭中途加入后确认日志恢复手动设置。再单独开启 EnableDebugLogging，确认普通模式可记录拒绝原因。观战测试需由房主开启 EnableLateJoin，客机如需独立日志请手动启用。

实机验收使用 1.1.0 房主及浏览者。检查降落后两人十人房显示 2/10，观战加入显示 3/10，断线后恢复 2/10，并复核回轨和 MoreCompany 列表。房主启用 LobbyControl 2.6.0 排队时，确认启动日志出现 `LobbyControl queue patch ready`，依次检查 `spectator reserved`、`Enqueued`、`Resumed`、`spectator arrived` 和 `observers=`。两名船员落地，一人进设施，第三人加入，应自动观战并可切换目标。检查室内外画面、语音、存活计数、断线重入和多人观战。验证仅真实死亡产生罚款、最后一名船员死亡仍触发团灭、返航中拒绝加入、回轨恢复操作以及第二局正常。再用未安装的客机测试状态提示，检查满员、踢出、版本不符与 LobbyControl 排队。核对双方 LogOutput.log 的 `[StayLobby]` 和异常记录。

在独立测试配置档中停用 LobbyControl，确认日志 `standalone join queue ready`。两人同时加入，检查 `join queued`、`join resumed`、`join synced` 的顺序，等待时拉杆应取消，队首断线后下一位应继续。在落地和回轨后分别邀请好友，验证观战和正常入队，再开始第二局。启用 LobbyControl 后仅应出现 `LobbyControl queue patch ready` 模式日志。

三端复测时全员导入同一构建。让房主和一位客机存活，另一位带 MoreCompany 饰品的客机落地后加入并说话。检查两名活人看不到模型、饰品和名字，也听不到其语音。让一名船员阵亡，确认其能听见观战者，另一位活人仍听不到。验证断线换人、回轨和下一局的外观、语音以及原有静音设置。

混装复测使用本次构建的房主与观战者，加一名未安装 StayLobby 的原版客机。原版客机先在轨道加入，落地后观战者进入。检查原版侧无观战者模型、入房提示、声音、时钟跳变和存活数变化。测试第一位观战者断线、第二位复用空位、结算、回轨姓名和语音、次局正常行动。核对房主日志 `deferred crew visibility` 与 `published crew`。分别关闭 `EnableLateJoin`、`AllowMixedLobby` 验证拒绝范围。

## 打包

在项目目录运行 `python package.py`（Python 3.11+、tcli 0.2.4）。脚本构建 Release，以 `thunderstore.toml` 生成 ZIP，并校验清单版本、图标和 DLL 哈希。产物位于 `dist/`。
