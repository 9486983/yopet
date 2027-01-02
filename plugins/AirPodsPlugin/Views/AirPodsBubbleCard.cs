using AirPodsPlugin.Core;
using Avalonia.Controls;

namespace AirPodsPlugin.Views;

/// <summary>
/// 打开耳机仓时在宠物气泡里弹出的电量卡。按型号选实现：
/// - 有 3D 旋转素材的型号（目前 AirPods 3）→ <see cref="AirPodsModelCard"/>（旋转动画 / 取下耳机后的静态排列）；
/// - 其它型号 → <see cref="AirPodsVectorCard"/>（矢量画的耳机与充电仓）。
/// 只创建一次，同一轮开盖期间收到的新广播只调用 <see cref="Update"/> 原地刷新。
/// </summary>
internal sealed class AirPodsBubbleCard
{
    private readonly Control _root;
    private readonly AirPodsModelCard? _modelCard;
    private readonly AirPodsVectorCard? _vectorCard;

    public Control Root => _root;

    /// <summary>卡片此刻是否还挂在气泡里（用户点了关闭 / 自动收起后变为 false）。</summary>
    public bool IsAttached { get; private set; }

    public AirPodsBubbleCard(AirPodsViewState initial)
    {
        if (AirPodsAssets.HasSpinAssets(initial.ModelId))
        {
            _modelCard = new AirPodsModelCard();
            _root = _modelCard.Root;
            _modelCard.Update(initial);
        }
        else
        {
            _vectorCard = new AirPodsVectorCard(initial);
            _root = _vectorCard.Root;
        }

        _root.AttachedToVisualTree += (_, _) => IsAttached = true;
        _root.DetachedFromVisualTree += (_, _) => IsAttached = false;
    }

    public void Update(AirPodsViewState state)
    {
        _modelCard?.Update(state);
        _vectorCard?.Update(state);
    }
}
