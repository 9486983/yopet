using AirPodsPlugin.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace AirPodsPlugin.Views;

/// <summary>
/// 没有 3D 素材的型号用的卡片（矢量画的耳机 + 充电仓）：
/// 左边两只耳机、右边充电仓，下方绿色电量环；左右电量不同时拆成两个小环，
/// 没有充电仓的型号（AirPods Max / Beats）只显示耳机本体。
/// </summary>
internal sealed class AirPodsVectorCard
{
    private readonly Grid _root;
    private readonly Control _budsHost;
    private readonly Control _caseHost;

    private readonly BatteryBadge _budsBadge;
    private readonly BatteryBadge _leftBadge;
    private readonly BatteryBadge _rightBadge;
    private readonly StackPanel _budsDual;
    private readonly BatteryBadge _caseBadge;

    public Control Root => _root;

    public AirPodsVectorCard(AirPodsViewState initial)
    {
        _budsBadge = new BatteryBadge();
        _leftBadge = new BatteryBadge();
        _rightBadge = new BatteryBadge();
        _caseBadge = new BatteryBadge();

        _budsDual = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Center,
            IsVisible = false,
            Children = { _leftBadge.Root, _rightBadge.Root },
        };

        var budsBadges = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { _budsBadge.Root, _budsDual },
        };

        var budsStack = new StackPanel
        {
            Spacing = 7,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Children =
            {
                new Viewbox
                {
                    Width = 96,
                    Height = 74,
                    Stretch = Avalonia.Media.Stretch.Uniform,
                    Child = HardwareArt.CreateEarbuds(),
                    VerticalAlignment = VerticalAlignment.Bottom,
                },
                budsBadges,
            },
        };

        var caseStack = new StackPanel
        {
            Spacing = 7,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Children =
            {
                new Viewbox
                {
                    Width = 66,
                    Height = 61,
                    Stretch = Avalonia.Media.Stretch.Uniform,
                    Child = HardwareArt.CreateCase(),
                    VerticalAlignment = VerticalAlignment.Bottom,
                },
                _caseBadge.Root,
            },
        };

        _root = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("1.08*,*"),
            ColumnSpacing = 2,
        };

        _budsHost = budsStack;
        _caseHost = caseStack;

        Grid.SetColumn(_budsHost, 0);
        Grid.SetColumn(_caseHost, 1);
        _root.Children.Add(_budsHost);
        _root.Children.Add(_caseHost);

        Update(initial);
    }

    public void Update(AirPodsViewState state)
    {
        ApplyLayout(state.HasCase);

        var left = state.LeftBattery;
        var right = state.RightBattery;

        var singleValue = left ?? right;
        var sameLevel = left is null || right is null || left == right;

        if (singleValue is null && left is null && right is null)
            singleValue = null;

        if (sameLevel)
        {
            _budsBadge.Root.IsVisible = true;
            _budsDual.IsVisible = false;
            _budsBadge.Update(singleValue, state.LeftCharging || state.RightCharging);
        }
        else
        {
            _budsBadge.Root.IsVisible = false;
            _budsDual.IsVisible = true;
            _leftBadge.Update(left, state.LeftCharging);
            _rightBadge.Update(right, state.RightCharging);
        }

        if (state.HasCase)
            _caseBadge.Update(state.CaseBattery, state.CaseCharging);
    }

    /// <summary>没有充电仓的型号（AirPods Max、Beats 头戴/挂脖）只显示耳机本体，居中占满。</summary>
    private void ApplyLayout(bool hasCase)
    {
        _caseHost.IsVisible = hasCase;

        if (hasCase)
        {
            _root.ColumnDefinitions = new ColumnDefinitions("1.08*,*");
            Grid.SetColumn(_budsHost, 0);
            _budsHost.HorizontalAlignment = HorizontalAlignment.Center;
            return;
        }

        _root.ColumnDefinitions = new ColumnDefinitions("*");
        Grid.SetColumn(_budsHost, 0);
        _budsHost.HorizontalAlignment = HorizontalAlignment.Center;
    }
}
