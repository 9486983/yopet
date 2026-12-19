using Avalonia;
using Avalonia.Media;
using TKCode.Arc.Motion;

namespace yopet.UI.Animation;

/// <summary>
/// 宠物右上角进度环动画：倾斜的五角星沿椭圆轨道公转，近大远小（行星式），并在最近/最远点高亮。
///
/// 这是「功能上报」（任务运行中状态），不是装饰动效，因此 Reduced 动效等级下照常运行。
/// 从 PetWindow.axaml.cs 抽出：只依赖三个可视化元素（星星容器、轨道椭圆、高亮叠加层），
/// 每帧只改 RenderTransform / Opacity 的数值，不碰布局、不新建对象。
/// </summary>
public sealed class OrbitRingAnimation : IDisposable
{
    private static readonly TimeSpan OrbitPeriod = TimeSpan.FromMilliseconds(1400);

    // 轨道投影：水平半径拉开、垂直半径压扁 = 轨道平面倾斜；深度由 sin 相位给出，越近越大越实、越远越小越淡
    private const double OrbitRadiusX = 9;
    private const double OrbitRadiusY = 2.4;
    private const double OrbitNearScale = 1.1;
    private const double OrbitFarScale = 0.62;
    private const double OrbitNearOpacity = 1.0;
    private const double OrbitFarOpacity = 0.35;

    // 轨道平面整体再斜 -14°：椭圆长轴斜过来，更像从侧上方看到的行星轨道（与轨道椭圆的 RotateTransform 同角）
    private const double OrbitPlaneDegrees = -14;
    private static readonly double OrbitPlaneRad = OrbitPlaneDegrees * Math.PI / 180;
    private static readonly double OrbitPlaneCos = Math.Cos(OrbitPlaneRad);
    private static readonly double OrbitPlaneSin = Math.Sin(OrbitPlaneRad);

    // 星星自转：每次启动时在区间内随机一个角速度（度/秒），慢悠悠地转，不会快到晃眼
    private const double OrbitSpinMinDegreesPerSecond = 80;
    private const double OrbitSpinMaxDegreesPerSecond = 180;

    // 最近点（phase 0.25）和最远点（phase 0.75）都高亮闪一下：整颗星叠白色脉冲。
    // 最远点本来压到 OrbitFarOpacity（0.35），先临时把星星透明度抬回来，闪起来才看得见。
    private const double OrbitNearPhase = 0.25;
    private const double OrbitFarPhase = 0.75;
    private const double OrbitGlintWindow = 0.085;   // 高亮衰减窗口（公转相位），约 0.24 秒
    private const double OrbitGlintMaxOpacity = 0.8; // 峰值时白色叠加层的透明度：星星明显提亮但仍是星形
    private const double OrbitFarFlashBoost = 0.55;  // 最远点闪烁时额外抬高的透明度（叠加在 0.35 上）

    private readonly Visual _starHost;
    private readonly Visual _track;
    private readonly Visual _starGlint;

    // 变换对象一次创建、逐帧复用：每帧只写几个数值，不新建对象、不触发布局
    // 星星保持正着自转（不做平面压扁 / 倾斜，保证星形始终清晰）
    private readonly RotateTransform _orbitSpin = new();
    private readonly RotateTransform _orbitTrackTilt = new(OrbitPlaneDegrees);
    private readonly ScaleTransform _orbitScale = new(1, 1);
    private readonly TranslateTransform _orbitMove = new();
    private TransformGroup? _orbitTransform;
    private MotionTimeline? _orbitTimeline;

    private double _orbitSpinDegreesPerOrbit;
    private double _orbitSpinAngle;
    private double _lastOrbitPhase;

    public OrbitRingAnimation(Visual starHost, Visual track, Visual starGlint)
    {
        _starHost = starHost;
        _track = track;
        _starGlint = starGlint;
        // 倾角固定，构造时就挂上，避免启停之间反复改属性
        _track.RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative);
        _track.RenderTransform = _orbitTrackTilt;
    }

    /// <summary>开始公转动画（重复调用会先停掉上一轮）。</summary>
    public void Start()
    {
        Stop();
        // 自转速率随机：度/秒 → 每次公转（OrbitPeriod）转过的角度
        var spinDegreesPerSecond = OrbitSpinMinDegreesPerSecond
            + Random.Shared.NextDouble() * (OrbitSpinMaxDegreesPerSecond - OrbitSpinMinDegreesPerSecond);
        _orbitSpinDegreesPerOrbit = spinDegreesPerSecond * OrbitPeriod.TotalSeconds;
        _orbitSpinAngle = 0;
        _lastOrbitPhase = 0;
        _orbitSpin.Angle = 0;

        // 轴心显式设为相对中心（XAML 里 0.5,0.5 会被当成绝对坐标）
        var center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative);
        _starHost.RenderTransformOrigin = center;
        // 变换顺序（从先到后）：自转 → 近大远小 → 位移（星星不倾斜）
        _orbitTransform ??= new TransformGroup
        {
            Children = new Transforms { _orbitSpin, _orbitScale, _orbitMove },
        };
        _starHost.RenderTransform = _orbitTransform;
        _orbitTimeline = MotionKit.StartClock(_starHost, OrbitPeriod, StepOrbit);
    }

    /// <summary>停止动画并复位到初始状态。</summary>
    public void Stop()
    {
        if (_orbitTimeline == null) return;
        _orbitTimeline.Dispose();
        _orbitTimeline = null;
        _orbitMove.X = 0;
        _orbitMove.Y = 0;
        _orbitSpin.Angle = 0;
        _starHost.Opacity = 1;
        _starGlint.Opacity = 0;
    }

    public void Dispose() => Stop();

    /// <summary>
    /// 公转一帧：phase 0..1 → 椭圆轨道位置（整体倾斜 OrbitPlaneDegrees） + 近大远小（深度 = sin 相位）
    /// + 自转（按推进的公转相位换算时间增量累加角度）+ 最近 / 最远点高亮。
    /// </summary>
    private void StepOrbit(double phase)
    {
        var angle = phase * 2 * Math.PI;
        var depth = Math.Sin(angle);          // -1 = 最远，+1 = 最近
        var near = (depth + 1) * 0.5;         // 0..1

        var localX = OrbitRadiusX * Math.Cos(angle);
        var localY = OrbitRadiusY * depth;    // 近处偏下、远处偏上，形成俯视倾斜轨道的错觉
        _orbitMove.X = localX * OrbitPlaneCos - localY * OrbitPlaneSin;
        _orbitMove.Y = localX * OrbitPlaneSin + localY * OrbitPlaneCos;
        var scale = OrbitFarScale + (OrbitNearScale - OrbitFarScale) * near;
        _orbitScale.ScaleX = scale;
        _orbitScale.ScaleY = scale;

        // 自转：公转一圈 phase 从 1 回到 0，这里按相位差换算出本帧推进的时间比例
        var phaseDelta = phase - _lastOrbitPhase;
        if (phaseDelta < 0) phaseDelta += 1;
        _lastOrbitPhase = phase;
        _orbitSpinAngle += phaseDelta * _orbitSpinDegreesPerOrbit;
        _orbitSpin.Angle = _orbitSpinAngle % 360;

        // 最近 / 最远点高亮：smoothstep 淡入淡出，整颗星星提亮一下。
        // 最远点基础透明度很低（0.35），闪烁时把它抬起来，否则白色叠加层也跟着变淡看不见。
        var nearPulse = GlintPulse(phase, OrbitNearPhase);
        var farPulse = GlintPulse(phase, OrbitFarPhase);
        var baseOpacity = OrbitFarOpacity + (OrbitNearOpacity - OrbitFarOpacity) * near;
        _starHost.Opacity = Math.Min(1.0, baseOpacity + farPulse * OrbitFarFlashBoost);
        _starGlint.Opacity = Math.Max(nearPulse, farPulse) * OrbitGlintMaxOpacity;
    }

    /// <summary>相位脉冲：离 center 越近越亮（0..1，smoothstep），窗口外为 0；相位是环形的。</summary>
    private static double GlintPulse(double phase, double center)
    {
        var distance = Math.Abs(phase - center);
        if (distance > 0.5) distance = 1 - distance;
        if (distance >= OrbitGlintWindow) return 0;
        var t = 1 - distance / OrbitGlintWindow;
        return t * t * (3 - 2 * t);
    }
}
