using AirPodsPlugin.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace AirPodsPlugin.Views;

/// <summary>
/// 有 3D 素材的型号（目前是 AirPods 3）用的卡片，分两种形态：
/// - 两只耳机都在仓里（盖开着）：播放 360° 旋转动画（iOS 原版那种慢慢地转），下方是「双耳合并电量环 + 充电仓环」；
/// - 有耳机被拿出仓：动画停下，换成静态排列图（两只耳机在左、充电仓在右），
///   下方是 Ⓛ / Ⓡ / 电池 三个独立电量环，和 iPhone 上的样子一致。
///
/// 卡片内容宽度固定 196（宠物气泡 220 减去左右各 12 的内边距），排列位置按这个宽度算。
/// 动画用 TopLevel.RequestAnimationFrame 跟着渲染帧走，按经过的时间取帧（30fps 素材、6 秒一圈），
/// 不依赖定时器刻度，不会因为定时器抖动摇一下顿一下。
/// </summary>
internal sealed class AirPodsModelCard
{
    private const double CardWidth = 196;

    // ── 旋转态（两只耳机都在仓里）──
    private const double SpinArtWidth = 196;
    private const double SpinArtHeight = 98;   // 2:1，和素材一致

    // ── 排列态（有耳机拿出仓）──
    // 三列宽度 60 / 50 / 86 → 列中心 30 / 85 / 140：
    // 从上到下与左耳、右耳、充电仓三张图对齐；中间的右耳列要放得下「Ⓡ 100%」整条标注（约 38 宽），
    // 所以不能再窄（原先把右耳列压到 29，标注挤在一起）。
    private const string ArrangedColumns = "60,50,86";
    // 排列态图片行的行高：和旋转态的素材高度（98）相同，两种形态的卡片总高因此完全一致
    private const double ArrangedArtHeight = 98;
    private const double BudWidth = 31;
    private const double BudHeight = 51;
    private const double CaseWidth = 76;
    private const double CaseHeight = 65;

    private readonly Grid _root;
    private readonly Grid _spinPanel;
    private readonly Grid _arrangedPanel;
    private readonly Grid _spinArtHost;
    private readonly Grid _arrangedArtHost;
    private readonly Grid _spinBadges;
    private readonly Grid _arrangedBadges;

    private readonly Image _spinImage;
    private readonly BatteryBadge _budsBadge;
    private readonly BatteryBadge _caseBadge;
    private readonly BatteryBadge _leftBadge;
    private readonly BatteryBadge _rightBadge;
    private readonly BatteryBadge _arrangedCaseBadge;

    private readonly AirPodsModelAssets _assets;

    private CroppedBitmap[]? _frames;
    private int _frameIndex;
    private double _framePosition;
    private long _lastTickTicks;
    private bool _rafRunning;
    private bool? _spinMode;

    public Control Root => _root;

    public bool IsAttached { get; private set; }

    public AirPodsModelCard(AirPodsModelAssets assets)
    {
        _assets = assets;

        // ── 旋转态：一张 196×98 的动画图 ──
        _spinImage = new Image
        {
            Width = SpinArtWidth,
            Height = SpinArtHeight,
            Stretch = Stretch.Uniform,
            IsHitTestVisible = false,
        };
        _spinArtHost = new Grid
        {
            Width = SpinArtWidth,
            Height = SpinArtHeight,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { _spinImage },
        };

        // ── 排列态：左耳、右耳、充电仓三张静图 ──
        _arrangedArtHost = new Grid
        {
            Width = CardWidth,
            Height = ArrangedArtHeight,
            HorizontalAlignment = HorizontalAlignment.Center,
            ColumnDefinitions = new ColumnDefinitions(ArrangedColumns),
        };

        var budLeft = new Image
        {
            Source = assets.BudLeft,
            Width = BudWidth,
            Height = BudHeight,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        Grid.SetColumn(budLeft, 0);

        var budRight = new Image
        {
            Source = assets.BudRight,
            Width = BudWidth,
            Height = BudHeight,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        Grid.SetColumn(budRight, 1);

        var caseArt = new Image
        {
            Source = assets.CaseArt,
            Width = CaseWidth,
            Height = CaseHeight,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        Grid.SetColumn(caseArt, 2);

        _arrangedArtHost.Children.Add(budLeft);
        _arrangedArtHost.Children.Add(budRight);
        _arrangedArtHost.Children.Add(caseArt);

        // ── 旋转态的电量：双耳合并一个环 + 充电仓一个环 ──
        _budsBadge = new BatteryBadge(ringSize: 28, fontSize: 11);
        _caseBadge = new BatteryBadge(ringSize: 28, fontSize: 11);

        // 三列 80 / 24 / 92：耳机环中心 40、充电仓环中心 150，落在动画素材里两个物体
        // 实际占位的中心（约 40 / 152）正下方，而不是简单对半分。
        _spinBadges = new Grid
        {
            Width = CardWidth,
            HorizontalAlignment = HorizontalAlignment.Center,
            ColumnDefinitions = new ColumnDefinitions("80,24,92"),
        };
        Grid.SetColumn(_budsBadge.Root, 0);
        Grid.SetColumn(_caseBadge.Root, 2);
        _spinBadges.Children.Add(_budsBadge.Root);
        _spinBadges.Children.Add(_caseBadge.Root);

        // ── 排列态的电量：Ⓛ / Ⓡ / 电池 三个环（环大小、字号与旋转态一致，两种形态的行高才一样）──
        _leftBadge = new BatteryBadge(ringSize: 28, fontSize: 11, labelKind: BatteryLabelKind.Left);
        _rightBadge = new BatteryBadge(ringSize: 28, fontSize: 11, labelKind: BatteryLabelKind.Right);
        _arrangedCaseBadge = new BatteryBadge(ringSize: 28, fontSize: 11, labelKind: BatteryLabelKind.Case);

        _arrangedBadges = new Grid
        {
            Width = CardWidth,
            HorizontalAlignment = HorizontalAlignment.Center,
            ColumnDefinitions = new ColumnDefinitions(ArrangedColumns),
        };
        Grid.SetColumn(_leftBadge.Root, 0);
        Grid.SetColumn(_rightBadge.Root, 1);
        Grid.SetColumn(_arrangedCaseBadge.Root, 2);
        _arrangedBadges.Children.Add(_leftBadge.Root);
        _arrangedBadges.Children.Add(_rightBadge.Root);
        _arrangedBadges.Children.Add(_arrangedCaseBadge.Root);

        // 两种形态各自一个两行的面板，行高结构完全一样（图片行 98 + 间距 2 + 电量环行），
        // 所以「戴上耳机前（旋转）/ 后（排列）」切换时卡片宽高不变。
        // 动画素材底部自带约 12 DIP 透明留白，旋转态的间距给小一点，让"标题→图"和"图→电量环"看起来一样宽。
        _spinPanel = new Grid
        {
            RowDefinitions = new RowDefinitions("98,Auto"),
            RowSpacing = 2,
        };
        Grid.SetRow(_spinArtHost, 0);
        Grid.SetRow(_spinBadges, 1);
        _spinPanel.Children.Add(_spinArtHost);
        _spinPanel.Children.Add(_spinBadges);

        _arrangedPanel = new Grid
        {
            RowDefinitions = new RowDefinitions("98,Auto"),
            RowSpacing = 2,
        };
        Grid.SetRow(_arrangedArtHost, 0);
        Grid.SetRow(_arrangedBadges, 1);
        _arrangedPanel.Children.Add(_arrangedArtHost);
        _arrangedPanel.Children.Add(_arrangedBadges);

        _root = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 0, 0, 2),
        };
        _root.Children.Add(_spinPanel);
        _root.Children.Add(_arrangedPanel);

        _root.AttachedToVisualTree += (_, _) =>
        {
            IsAttached = true;
            if (_spinMode == true)
                StartAnimation();
        };
        _root.DetachedFromVisualTree += (_, _) =>
        {
            IsAttached = false;
            StopAnimation();
        };
    }

    public void Update(AirPodsViewState state)
    {
        var spin = state.BothInCaseState;
        SetSpinMode(spin);

        if (spin)
        {
            _budsBadge.Update(MergeBuds(state.LeftBattery, state.RightBattery), state.LeftCharging || state.RightCharging);
            _caseBadge.Update(state.CaseBattery, state.CaseCharging);
        }
        else
        {
            _leftBadge.Update(state.LeftBattery, state.LeftCharging);
            _rightBadge.Update(state.RightBattery, state.RightCharging);
            _arrangedCaseBadge.Update(state.CaseBattery, state.CaseCharging);
        }
    }

    /// <summary>双耳合并显示时取较小值（一只满一只半，就看更低的那个）。</summary>
    private static int? MergeBuds(int? left, int? right)
    {
        if (left is null) return right;
        if (right is null) return left;
        return Math.Min(left.Value, right.Value);
    }

    private void SetSpinMode(bool spin)
    {
        if (_spinMode == spin)
            return;

        _spinMode = spin;
        _spinPanel.IsVisible = spin;
        _arrangedPanel.IsVisible = !spin;

        if (spin)
        {
            EnsureFrames();
            if (IsAttached)
                StartAnimation();
        }
        else
        {
            StopAnimation();
        }
    }

    private void EnsureFrames()
    {
        if (_frames is not null)
            return;

        _frames = _assets.SpinFrames;
        _framePosition = _frameIndex;
        _spinImage.Source = _frames[_frameIndex % _frames.Length];
    }

    // ── 动画：跟渲染帧走，按经过时间取帧 ──

    private void StartAnimation()
    {
        if (_rafRunning)
            return;

        var top = TopLevel.GetTopLevel(_root);
        if (top is null)
            return;

        _rafRunning = true;
        _lastTickTicks = 0;
        top.RequestAnimationFrame(OnAnimationFrame);
    }

    private void StopAnimation()
    {
        _rafRunning = false;
    }

    private void OnAnimationFrame(TimeSpan timestamp)
    {
        if (!_rafRunning)
            return;

        var top = TopLevel.GetTopLevel(_root);
        if (top is null || _spinMode != true || !IsAttached)
        {
            _rafRunning = false;
            return;
        }

        if (_frames is { Length: > 0 } frames)
        {
            if (_lastTickTicks != 0)
            {
                var dt = (timestamp.Ticks - _lastTickTicks) / (double)TimeSpan.TicksPerSecond;
                // 掉帧或休眠回来时限制单帧跨度，避免图像"跳"一段
                if (dt > 0.25) dt = 0.25;
                if (dt > 0)
                {
                    var fps = frames.Length / AirPodsModelAssets.FrameSeconds;
                    _framePosition += dt * fps;
                    if (_framePosition >= frames.Length)
                        _framePosition %= frames.Length;

                    var index = (int)_framePosition;
                    if (index != _frameIndex)
                    {
                        _frameIndex = index;
                        _spinImage.Source = frames[index];
                    }
                }
            }
            _lastTickTicks = timestamp.Ticks;
        }

        top.RequestAnimationFrame(OnAnimationFrame);
    }
}
