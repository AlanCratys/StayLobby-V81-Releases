using BepInEx.Configuration;

namespace StayLobby
{
    internal static class Settings
    {
        internal static ConfigEntry<bool> EnableLateJoin, AllowMixedLobby, ShowLobbyStatus, ShowJoinDetails;
        internal static ConfigEntry<bool> EnableDebugLogging, ShowJoinNotifications;
        internal static ConfigEntry<bool> EnableQueue, WaitForSync, EnableInvites;

        internal static bool DebugEnabled => LobbyStatus.DebugEnabled(EnableLateJoin.Value, EnableDebugLogging.Value);

        internal static void Bind(ConfigFile config)
        {
            EnableLateJoin = config.Bind("Lobby", "EnableLateJoin", false, "【实验性功能】（仅房主生效，默认 false）开启后允许玩家在飞船降落后以观战身份中途加入，并自动开启本机详细日志，优先于手动日志设置。关闭后拒绝降落后加入，但仍保留 Steam 大厅，飞船回轨后可正常加入。");
            AllowMixedLobby = config.Bind("Lobby", "AllowMixedLobby", true, "【实验性功能】（仅房主且 EnableLateJoin 开启时生效，默认 true）开启后即使房内已有未装本 Mod 的原版船员也允许中途加入观战（中途加入者需支持混装协议，观战期间暂停发送语音）；关闭后仅在全员兼容时允许中途观战。");
            ShowLobbyStatus = config.Bind("Lobby", "ShowLobbyStatus", true, "（仅房主生效，默认 true）开启后在 Steam 房间名前显示 [已降落]、[结算中] 等实时阶段标记；关闭后保持原房间名。");
            ShowJoinDetails = config.Bind("Lobby", "ShowJoinDetails", true, "（仅房主生效，默认 true）开启后在拒绝中途加入时附带当前星球、存活人数与时间；关闭后仅返回简短拒绝提示。");
            ShowJoinNotifications = config.Bind("Lobby", "ShowJoinNotifications", true, "（仅房主独立模式生效，默认 true）开启后仅房主显示入房、排队、观战和拒绝申请弹窗；关闭后不弹提示。与 LobbyControl 共存时自动交由对方提示。");
            EnableDebugLogging = config.Bind("Debug", "EnableDebugLogging", false, "本机手动调试日志，默认 false。EnableLateJoin 开启时强制记录详细日志，关闭后恢复此设置。日志在 BepInEx/LogOutput.log，搜索 [Debug] 查看审批、观战、结算和回轨信息。");
            EnableQueue = config.Bind("Standalone", "EnableQueue", true, "（仅房主独立模式生效，默认 true）开启后无 LobbyControl 时启用入房排队机制（最多等待三人），降低并发入房异常；关闭后立即放行入房请求。");
            WaitForSync = config.Bind("Standalone", "WaitForSync", true, "（仅房主独立模式且 EnableQueue 开启时生效，默认 true）开启后等待排队玩家完成入房同步再允许飞船降落；关闭后不等待直接允许降落。");
            EnableInvites = config.Bind("Standalone", "EnableInvites", true, "（仅房主独立模式生效，默认 true）开启后恢复飞船降落及回轨后的 Steam 好友邀请按钮；关闭后沿用游戏默认邀请限制。");
        }
    }
}
