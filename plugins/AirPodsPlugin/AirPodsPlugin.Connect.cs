using AirPodsPlugin.Core;
using AirPodsPlugin.Views;
using yopet.Sdk;

namespace AirPodsPlugin;

public sealed partial class AirPodsPlugin : PluginBase
{
    // ── 「连接 / 断开」按钮 ──

    /// <summary>按常驻连接跟踪器的当前状态，给卡片上的按钮设好初始显示。</summary>
    private void BindCardConnectState(AirPodsBubbleCard card, ulong address)
    {
        if (address == PreviewAddress)
        {
            // 预览模式：按钮按可点显示
            card.SetConnectState(ConnectButtonState.Idle);
            return;
        }

        if (address == 0)
        {
            // 没在系统里找到这副耳机的配对记录：不给连接按钮
            card.SetConnectState(ConnectButtonState.Unavailable);
            return;
        }

        card.SetConnectState(_tracker?.IsConnected(address) == true
            ? ConnectButtonState.Connected
            : ConnectButtonState.Idle);
    }

    /// <summary>后台线程回调：某副耳机的连接状态变了（true = 已连接）。</summary>
    private void OnTrackedConnectionChanged(ulong address, bool connected)
    {
        Logger.Info(connected ? $"耳机已连接（{address:X12}）" : $"耳机已断开（{address:X12}）");

        if (connected)
            StartAudioNudge(address);
        else
            Interlocked.Increment(ref _connectSessionSeq); // 断开：停掉还在跑的观察循环

        var card = _card;
        if (card is not null && _cardAddress == address)
        {
            if (connected)
            {
                Post(() => card.SetConnectState(ConnectButtonState.Connected));
            }
            else
            {
                Post(() =>
                {
                    // 正在连的过程中「还没连上」不算状态变化，别把「连接中…」盖掉
                    if (card.ConnectState != ConnectButtonState.Connecting)
                        card.SetConnectState(ConnectButtonState.Idle);
                });
            }
        }

        if (address == _cardAddress)
        {
            if (connected)
                _connectWait?.TrySetResult(true);
            else
                _disconnectWait?.TrySetResult(true);
        }
    }

    /// <summary>点了「连接」：请系统把这副耳机连上（和 Windows 设置里的连接按钮同一机制）。</summary>
    private async Task RequestConnectAsync(AirPodsBubbleCard card, ulong address)
    {
        if (address == 0 || address == PreviewAddress)
            return;

        Post(() => card.SetConnectState(ConnectButtonState.Connecting));
        Logger.Info("正在请求连接耳机…");

        var wait = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _connectWait = wait;
        try
        {
            var accepted = await BluetoothAudio.ReconnectAsync(address).ConfigureAwait(false);
            if (!accepted)
            {
                Logger.Warn("连接请求被系统拒绝（耳机没配对？没开盖？超出范围？）");
                Post(() => card.SetConnectState(ConnectButtonState.Failed));
                return;
            }

            // 系统随后自己去建连接，连上那一刻由 monitor 实时通知
            if (await WaitSignalAsync(wait, ConnectWaitTimeout).ConfigureAwait(false))
            {
                Logger.Info("耳机已连接");
            }
            else
            {
                Logger.Warn("连接超时：没等到耳机连上");
                Post(() =>
                {
                    if (card.ConnectState == ConnectButtonState.Connecting)
                        card.SetConnectState(ConnectButtonState.Failed);
                });
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"连接耳机失败：{ex.Message}");
            Post(() => card.SetConnectState(ConnectButtonState.Failed));
        }
        finally
        {
            if (ReferenceEquals(_connectWait, wait))
                _connectWait = null;
        }
    }

    /// <summary>点了「断开连接」：请系统断开这副耳机。</summary>
    private async Task RequestDisconnectAsync(AirPodsBubbleCard card, ulong address)
    {
        if (address == 0 || address == PreviewAddress)
            return;

        Post(() => card.SetConnectState(ConnectButtonState.Disconnecting));
        Logger.Info("正在请求断开耳机…");

        var wait = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _disconnectWait = wait;
        try
        {
            var accepted = await BluetoothAudio.DisconnectAsync(address).ConfigureAwait(false);
            if (!accepted)
            {
                Logger.Warn("断开请求失败");
                Post(() => card.SetConnectState(ConnectButtonState.Connected));
                return;
            }

            if (await WaitSignalAsync(wait, DisconnectWaitTimeout).ConfigureAwait(false))
            {
                Logger.Info("耳机已断开");
            }
            else
            {
                Logger.Warn("断开超时：耳机还连着");
                Post(() =>
                {
                    if (card.ConnectState == ConnectButtonState.Disconnecting)
                        card.SetConnectState(ConnectButtonState.Connected);
                });
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"断开耳机失败：{ex.Message}");
            Post(() => card.SetConnectState(ConnectButtonState.Connected));
        }
        finally
        {
            if (ReferenceEquals(_disconnectWait, wait))
                _disconnectWait = null;
        }
    }

    /// <summary>等 monitor 发来的状态信号，超时返回 false。</summary>
    private static async Task<bool> WaitSignalAsync(TaskCompletionSource<bool> wait, TimeSpan timeout)
    {
        var done = await Task.WhenAny(wait.Task, Task.Delay(timeout)).ConfigureAwait(false);
        return done == wait.Task && wait.Task.Result;
    }
}
