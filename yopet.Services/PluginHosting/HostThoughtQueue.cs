using System.Threading.Channels;
using yopet.Sdk;

namespace yopet.Services.PluginHosting;

/// <summary>
/// 气泡消息队列 —— 用 <see cref="Channel{T}"/> 代替「ConcurrentQueue + Task.Delay 忙等」：
/// 入队轻量，消费端 <c>ReadAllAsync</c> 真正挂起（无消息时不占 CPU）；长任务运行期间自动让路，
/// 每条消息展示后在 finally 里收起气泡。
/// </summary>
internal sealed class HostThoughtQueue(
    Func<Task> waitForIdle,
    Action<string, string> show,
    Action hide)
{
    private readonly Channel<ThoughtMessage> _channel =
        Channel.CreateUnbounded<ThoughtMessage>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
        });

    private readonly Lock _gate = new();
    private Task? _consumer;

    public void Enqueue(ThoughtMessage message)
    {
        if (!_channel.Writer.TryWrite(message)) return;

        lock (_gate)
        {
            if (_consumer is null or { IsCompleted: true })
                _consumer = ConsumeAsync();
        }
    }

    public void Clear()
    {
        while (_channel.Reader.TryRead(out _)) { }
    }

    private async Task ConsumeAsync()
    {
        try
        {
            await foreach (var msg in _channel.Reader.ReadAllAsync())
            {
                // 有长任务在跑时让路：等任务结束（由 HostTaskRunner 唤醒），不做轮询
                await waitForIdle().ConfigureAwait(false);

                try
                {
                    show(msg.Title, msg.Text);
                    await Task.Delay(msg.DurationMs).ConfigureAwait(false);
                }
                catch { /* 单条消息失败不影响后续 */ }
                finally
                {
                    // 每条消息到时后都要收起气泡；不能只在队列循环结束后才隐藏，
                    // 而队列永远不会 Complete，否则最后一条消息会一直挂在屏幕上。
                    hide();
                }
            }
        }
        catch { /* 消费者崩溃时静默恢复：下一次入队会重新拉起 */ }
    }
}
