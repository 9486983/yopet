using Avalonia.Controls;
using yopet.Core.Models;

namespace yopet.Sdk;

/// <summary>
/// 宠物的「表现层」—— 气泡、表情、动画、长任务进度。
/// 只关心「宠物怎么动、怎么说」的组件可以只依赖本接口。
/// </summary>
public interface IPetSurface
{
    /// <summary>在宠物气泡中显示文字（标题 + 内容）；prioritize 为 true 时插队立即展示（默认 false，不打断交互气泡）</summary>
    void ShowThought(string title, string text, bool prioritize = false);

    /// <summary>
    /// 在宠物气泡中显示任意自定义控件（卡片 / 列表等），保持气泡原宽度。
    /// 新内容会顶替当前的自定义气泡内容；若当前有等待用户操作的弹窗气泡（如审批），则本次忽略，不打断用户。
    /// <paramref name="duration"/> 不为空时到期自动清空气泡。
    /// </summary>
    /// <summary>
    /// 在宠物气泡中显示任意自定义控件（卡片 / 列表等），保持气泡原宽度；若当前有交互弹窗气泡则忽略。
    /// <paramref name="prioritize"/> 为 true 时插队立即打断当前非交互气泡并展示；false 时按队列等待当前气泡结束后再展示（默认 false）。
    /// </summary>
    void ShowBubbleContent(Control content, string? title = null, TimeSpan? duration = null, bool prioritize = false);

    /// <summary>排队显示气泡消息，前一条播完再播下一条，不打断</summary>
    void EnqueueThought(ThoughtMessage message);

    /// <summary>清空未播的消息队列</summary>
    void ClearThoughtQueue();

    /// <summary>显示宠物反应 emoji（短暂弹出在宠物上方）</summary>
    void ShowReaction(string emoji, PetAnimation animation = PetAnimation.Wave);

    /// <summary>开始持续动画（长时间任务时展示状态，如"思考中"）</summary>
    void StartAnimation(PetAnimation animation);

    /// <summary>结束持续动画，恢复待机</summary>
    void StopAnimation();

    /// <summary>在指定动画状态下执行异步委托，执行完毕后自动恢复待机</summary>
    Task RunWithAnimation(PetAnimation animation, Func<CancellationToken, Task> action);

    /// <summary>在多个动画间轮换执行异步委托（适用于长时间任务），支持取消</summary>
    Task RunWithAnimation(IEnumerable<PetAnimation> animations, Func<CancellationToken, Task> action);

    /// <summary>取消当前正在执行的 RunWithAnimation 任务</summary>
    void CancelCurrentTask();
}
