using AirPodsPlugin.Core;
using AirPodsPlugin.Views;
using yopet.Sdk;

namespace AirPodsPlugin;

public sealed partial class AirPodsPlugin : PluginBase
{
    // ── 调试预览动作（Api，不在右键菜单显示） ──

    private void RegisterPreviewAction(IPluginHost host)
    {
        // 调试用：不在右键菜单显示，供 Agent / MCP 触发预览
        host.RegisterAction(new PluginAction
        {
            Key = "airpods_preview",
            Name = "AirPods 弹窗预览",
            Emoji = "🎧",
            Description = "弹出一次 AirPods 电量卡片（调试用）：mode=spin 仓内旋转 / arranged 取出后排列",
            Target = ActionTarget.Api,
            Parameters = new[]
            {
                new PluginActionParameter("mode", "string", "spin（默认）或 arranged", Required: false, DefaultValue: "spin"),
                new PluginActionParameter("model", "string", "3（默认）/ 1 / 2", Required: false, DefaultValue: "3"),
                new PluginActionParameter("connect", "string", "调试按钮状态：idle / connecting / connected / disconnecting / failed / unavailable", Required: false, DefaultValue: ""),
            },
            InvokeCallback = PreviewAsync,
        });
    }

    private Task<string?> PreviewAsync(IReadOnlyDictionary<string, string?> args)
    {
        var mode = args.TryGetValue("mode", out var raw) && !string.IsNullOrWhiteSpace(raw)
            ? raw.Trim().ToLowerInvariant()
            : "spin";
        var spinning = mode != "arranged";

        var model = args.TryGetValue("model", out var rawModel) && !string.IsNullOrWhiteSpace(rawModel)
            ? rawModel.Trim()
            : "3";
        var (modelId, modelName) = model switch
        {
            "1" => ((ushort)0x2002, "AirPods (第 1 代)"),
            "2" => ((ushort)0x200F, "AirPods (第 2 代)"),
            _ => ((ushort)0x2013, "AirPods (第 3 代)"),
        };

        var state = new AirPodsViewState
        {
            ModelId = modelId,
            ModelName = modelName,
            HasCase = true,
            BothInCase = spinning,
            LidOpened = true,
            BluetoothAddress = PreviewAddress,
            LeftBattery = 100,
            LeftCharging = true,
            RightBattery = 100,
            RightCharging = spinning,
            CaseBattery = spinning ? 73 : 71,
            CaseCharging = false,
        };

        // 调试用：指定「连接」按钮显示成什么状态
        ConnectButtonState? buttonState = args.TryGetValue("connect", out var rawConnect) && !string.IsNullOrWhiteSpace(rawConnect)
            ? rawConnect.Trim().ToLowerInvariant() switch
            {
                "connecting" => ConnectButtonState.Connecting,
                "connected" => ConnectButtonState.Connected,
                "disconnecting" => ConnectButtonState.Disconnecting,
                "failed" => ConnectButtonState.Failed,
                "unavailable" => ConnectButtonState.Unavailable,
                _ => ConnectButtonState.Idle,
            }
            : null;

        return InvokeAsync<string?>(() =>
        {
            var host = _host;
            if (host is null)
                return null;

            // 预览总是重新弹一次
            _card = null;
            _popupLive = false;
            ShowCard(host, state, ResolveTitle(state.BluetoothAddress, state.ModelName), TimeSpan.FromSeconds(Math.Max(DurationSeconds, 8)));
            if (buttonState is { } requested)
                _card?.SetConnectState(requested);
            return $"已弹出 AirPods 预览（{(spinning ? "仓内旋转" : "取出排列")}）";
        });
    }
}
