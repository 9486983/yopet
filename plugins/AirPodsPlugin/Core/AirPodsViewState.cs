namespace AirPodsPlugin.Core;

/// <summary>
/// 卡片渲染用的合并状态：当前广播 + 本轮开盖期间缓存过的电量。
/// 耳机拿出仓后广播里可能不再带耳机仓/另一只耳机的电量，这里用本轮缓存兜底，
/// 避免弹窗上突然出现「—」（iPhone 也是保留最近一次读到的数值）。
/// </summary>
internal sealed class AirPodsViewState
{
    public required ushort ModelId { get; init; }
    public required string ModelName { get; init; }
    public required bool HasCase { get; init; }
    public required bool BothInCase { get; init; }

    /// <summary>这副耳机在系统里配对设备的经典蓝牙地址（0 = 没找到）：点「连接」和取标题名字都用它。</summary>
    public required ulong BluetoothAddress { get; init; }

    /// <summary>盖子是开着的（仅带仓的型号有意义；合盖时这个值为 false）。</summary>
    public required bool LidOpened { get; init; }

    public int? LeftBattery { get; init; }
    public bool LeftCharging { get; init; }
    public int? RightBattery { get; init; }
    public bool RightCharging { get; init; }
    public int? CaseBattery { get; init; }
    public bool CaseCharging { get; init; }

    /// <summary>左右耳都放回仓里、盖子开着 —— 对应 iOS 那个会转的 3D 动画。</summary>
    public bool BothInCaseState => HasCase && BothInCase;
}
