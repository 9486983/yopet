namespace AirPodsPlugin.Core;

/// <summary>
/// 一条 AirPods 邻近配对广播（Apple 厂商数据 0x004C，类型 0x07 Proximity Pairing）解析后的状态。
/// 布局（共 27 字节，小端）：
///   [0] 0x07 类型  [1] 0x19 后续长度  [2] 0x01  [3..4] 型号 ID
///   [5] 状态位：bit1 当前耳机在耳  bit2 两只都在仓  bit3 另一只在耳  bit5 由左耳发出
///   [6] 电量：低 4 位=当前耳机 高 4 位=另一只（0..10 表示 0%~100%，其它值=不可用）
///   [7] 低 4 位=耳机仓电量；bit4/5/6=当前耳机/另一只/耳机仓充电中
///   [8] bit0..2 开关盖计数，bit3=盖已合上
///   [9] 颜色  [11..26] 不可解析的哈希
/// 协议细节参考 AirPodsDesktop（SpriteOvO/AirPodsDesktop，GPL-3.0）的 AppleCP 定义。
/// </summary>
internal sealed class AirPodsAdvertisement
{
    public required sbyte Rssi { get; init; }
    public required ushort ModelId { get; init; }
    public required string ModelName { get; init; }

    public int? LeftBattery { get; init; }
    public int? RightBattery { get; init; }
    public int? CaseBattery { get; init; }

    public bool LeftCharging { get; init; }
    public bool RightCharging { get; init; }
    public bool CaseCharging { get; init; }

    public bool BothInCase { get; init; }
    public bool LidOpened { get; init; }

    /// <summary>该型号是否有「耳机仓开合」概念（AirPods Max / Beats 头戴没有仓）。</summary>
    public bool HasCase { get; init; }
}

internal static class AirPodsProtocol
{
    /// <summary>归一化后的百分比（0~100）；不可用时为 null。</summary>
    private static int? NibbleToPercent(int nibble) => nibble is >= 0 and <= 10 ? nibble * 10 : null;

    public static bool TryParse(sbyte rssi, ReadOnlySpan<byte> data, out AirPodsAdvertisement? adv)
    {
        adv = null;
        if (data.Length < 12 || data[0] != 0x07)
            return false;

        // 第 2 字节是后续长度；附件里偶尔会有尾巴，按协议要求必须一致才认。
        if (data[1] != data.Length - 2)
            return false;

        var modelId = (ushort)(data[3] | (data[4] << 8));
        var status = data[5];

        var leftBroadcast = ((status >> 5) & 1) == 1;
        var bothInCase = ((status >> 2) & 1) == 1;

        var currBattery = NibbleToPercent(data[6] & 0x0F);
        var anotBattery = NibbleToPercent((data[6] >> 4) & 0x0F);
        var caseBattery = NibbleToPercent(data[7] & 0x0F);

        var currCharging = ((data[7] >> 4) & 1) == 1;
        var anotCharging = ((data[7] >> 5) & 1) == 1;
        var caseCharging = ((data[7] >> 6) & 1) == 1;

        var lidOpened = ((data[8] >> 3) & 1) == 0;

        var modelName = ModelNameOf(modelId);
        var singleBattery = SingleBatteryModels.Contains(modelId);
        var hasCase = !singleBattery;

        int? leftBattery, rightBattery;
        bool leftCharging, rightCharging;

        if (singleBattery)
        {
            // 单电芯设备：当前发出方 / 另一只携带的都是同一块电池，谁有值用谁。
            var primary = leftBroadcast ? currBattery : anotBattery;
            var secondary = leftBroadcast ? anotBattery : currBattery;
            var value = primary ?? secondary;
            leftBattery = rightBattery = value;
            leftCharging = rightCharging = leftBroadcast ? currCharging : anotCharging;
            caseBattery = null;
            caseCharging = false;
            bothInCase = false;
            lidOpened = false;
        }
        else
        {
            leftBattery = leftBroadcast ? currBattery : anotBattery;
            rightBattery = leftBroadcast ? anotBattery : currBattery;
            leftCharging = leftBroadcast ? currCharging : anotCharging;
            rightCharging = leftBroadcast ? anotCharging : currCharging;
        }

        adv = new AirPodsAdvertisement
        {
            Rssi = rssi,
            ModelId = modelId,
            ModelName = modelName,
            LeftBattery = leftBattery,
            RightBattery = rightBattery,
            CaseBattery = caseBattery,
            LeftCharging = leftCharging,
            RightCharging = rightCharging,
            CaseCharging = hasCase && caseCharging,
            BothInCase = bothInCase,
            LidOpened = lidOpened,
            HasCase = hasCase,
        };
        return true;
    }

    /// <summary>头戴 / 挂脖类：只有一块电池、没有耳机仓。</summary>
    private static readonly HashSet<ushort> SingleBatteryModels =
    [
        0x2003, // Powerbeats 3
        0x2005, // Beats X
        0x2006, // Beats Solo 3
        0x200A, // AirPods Max
        0x201F, // AirPods Max (USB-C)
        0x202D, // AirPods Max (USB-C)
    ];

    private static readonly Dictionary<ushort, string> ModelNames = new()
    {
        [0x2002] = "AirPods (第 1 代)",
        [0x200F] = "AirPods (第 2 代)",
        [0x2013] = "AirPods (第 3 代)",
        [0x2019] = "AirPods 4",
        [0x201B] = "AirPods 4 (主动降噪)",
        [0x2030] = "AirPods 5",
        [0x2036] = "AirPods 5",
        [0x200E] = "AirPods Pro",
        [0x2014] = "AirPods Pro (第 2 代)",
        [0x2024] = "AirPods Pro (第 2 代)",
        [0x2027] = "AirPods Pro (第 3 代)",
        [0x200A] = "AirPods Max",
        [0x201F] = "AirPods Max (USB-C)",
        [0x202D] = "AirPods Max (USB-C)",
        [0x2003] = "Powerbeats 3",
        [0x2005] = "Beats X",
        [0x2006] = "Beats Solo 3",
        [0x2012] = "Beats Fit Pro",
    };

    public static string ModelNameOf(ushort modelId) =>
        ModelNames.TryGetValue(modelId, out var name) ? name : "AirPods";

    /// <summary>这个型号 ID 是不是我们认识的 AirPods / Beats 型号。</summary>
    public static bool IsKnownModel(ushort modelId) => ModelNames.ContainsKey(modelId);

    /// <summary>这个型号是否有耳机仓（头戴 / 挂脖没有）。</summary>
    public static bool HasCaseFor(ushort modelId) => !SingleBatteryModels.Contains(modelId);
}
