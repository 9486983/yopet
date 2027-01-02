using AirPodsPlugin.Core;
using yopet.Sdk;

namespace AirPodsPlugin;

public sealed partial class AirPodsPlugin : PluginBase
{
    /// <summary>耳机取出后等这么久才催音频端点：给「戴上耳机」留时间，避免刚切过去又因入耳检测再折腾一次链路。</summary>
    private const int AudioNudgeSettleMs = 2500;

    // ── 广播处理（后台线程） ──

    private void OnPairedDevice(string name, ulong address)
    {
        lock (_namesLock)
        {
            if (!_pairedNames.Contains(name))
                _pairedNames.Add(name);
            if (address != 0)
                _pairedNamesByAddress[address] = name;
        }
    }

    private void OnAdvertisement(AirPodsAdvertisement adv)
    {
        // 太远的 Apple 设备（别人的耳机、路过的手机）不参与判断
        if (adv.Rssi < RssiThreshold)
            return;

        bool trigger;
        bool inCaseClosed = false;
        bool lidJustClosed = false;
        AirPodsViewState view;

        lock (_stateLock)
        {
            var now = DateTime.UtcNow;
            var gapSeconds = (now - _lastAdvAt).TotalSeconds;
            var isNewSession = !_sessionActive || gapSeconds > SessionGapSeconds;

            if (isNewSession)
            {
                _sessionActive = true;
                _seenClosed = false;
                _cachedLeft = null;
                _cachedRight = null;
                _cachedCase = null;
                _cachedCaseCharging = false;
            }

            _lastAdvAt = now;
            trigger = false;

            if (adv.HasCase)
            {
                inCaseClosed = adv.BothInCase && !adv.LidOpened;
                if (inCaseClosed)
                {
                    // 看到关上盖子的广播：下一轮开盖要重新弹
                    if (!_seenClosed)
                    {
                        Logger.Info("检测到合盖");
                        lidJustClosed = true;
                    }
                    _seenClosed = true;
                }
                else if (adv.BothInCase && adv.LidOpened && (isNewSession || _seenClosed))
                {
                    trigger = true;
                    _seenClosed = false;
                }
            }
            else if (isNewSession)
            {
                // 没有仓的型号（AirPods Max / Beats）：一批广播出现就算“打开”
                trigger = true;
            }

            // 缓存本轮见过的电量
            if (adv.LeftBattery is { } left)
                _cachedLeft = left;
            if (adv.RightBattery is { } right)
                _cachedRight = right;
            if (adv.CaseBattery is { } caseBattery)
            {
                _cachedCase = caseBattery;
                _cachedCaseCharging = adv.CaseCharging;
            }

            // 耳机拿出仓后广播里缺的电量用本轮缓存补上，避免弹窗上突然变成「—」
            view = new AirPodsViewState
            {
                ModelId = adv.ModelId,
                ModelName = adv.ModelName,
                HasCase = adv.HasCase,
                BothInCase = adv.BothInCase,
                // 广播地址是随机轮换的私有地址：按型号换算成系统里配对的经典地址（找不到就是 0）
                BluetoothAddress = BluetoothAudio.FindPairedAddressByModel(adv.ModelId),
                LidOpened = adv.LidOpened,
                LeftBattery = adv.LeftBattery ?? _cachedLeft,
                LeftCharging = adv.LeftCharging,
                RightBattery = adv.RightBattery ?? _cachedRight,
                RightCharging = adv.RightCharging,
                CaseBattery = adv.CaseBattery ?? _cachedCase,
                CaseCharging = adv.CaseBattery is null ? _cachedCaseCharging : adv.CaseCharging,
            };

            // 每副耳机最近一次状态：单击宠物弹页面时用它
            if (view.BluetoothAddress != 0)
                _lastViews[view.BluetoothAddress] = view;

            if (adv.HasCase && !adv.BothInCase && !_budsTakenOut)
            {
                // 先写时刻再立标志：观察循环看到标志为 true 时，时刻一定已经写好
                _budsTakenOutAt = Environment.TickCount64;
                _budsTakenOut = true;
            }
        }

        // 广播里见到的地址也挂上连接监听（幂等；0 会被忽略）
        _tracker?.Track(view.BluetoothAddress);

        if (inCaseClosed)
        {
            // 耳机放回仓并合上盖子（新一轮合盖）：稍后帮系统把蓝牙断开
            if (lidJustClosed)
                ScheduleAutoDisconnect(view.BluetoothAddress);
        }
        else
        {
            // 开盖 / 耳机取出：作废还没执行的自动断开
            Interlocked.Increment(ref _autoDisconnectSeq);
        }

        Post(() => ApplyToUi(view, trigger));
    }

    /// <summary>
    /// 耳机放回仓并合上盖子：等一小会儿（给「合上又马上开盖」留反悔时间）就帮系统断开蓝牙。
    /// 不帮的话 AirPods 自己要拖二十来秒才断，这段时间声音还卡在耳机上没切回别的音响。
    /// </summary>
    private void ScheduleAutoDisconnect(ulong address)
    {
        if (address == 0 || !IsEnabled || !IsAutoDisconnectEnabled)
            return;

        var tracker = _tracker;
        if (tracker is null || !tracker.IsConnected(address))
            return; // 没连着就不折腾

        var seq = Interlocked.Increment(ref _autoDisconnectSeq);
        Logger.Info("耳机放回仓并合盖：稍后自动断开蓝牙");

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(AutoDisconnectDelay).ConfigureAwait(false);
                // 期间开盖 / 取出耳机 → 取消
                if (Volatile.Read(ref _autoDisconnectSeq) != seq || !tracker.IsConnected(address))
                    return;

                Logger.Info("自动断开耳机（放回仓合盖）");
                if (!await BluetoothAudio.DisconnectAsync(address).ConfigureAwait(false))
                    Logger.Warn("自动断开请求失败");
            }
            catch (Exception ex)
            {
                Logger.Warn($"自动断开耳机失败：{ex.Message}");
            }
        });
    }

    /// <summary>
    /// 蓝牙 ACL 连上之后，Windows 还要过好一会儿（实测 7~11 秒）才把 A2DP 音频端点拉起来，
    /// 系统要等端点 ACTIVE 才会把默认输出切过来。这里在耳机**取出仓之后**盯着端点，
    /// 没就绪就隔一会用 ONESHOT_RECONNECT 催一下（和「连接」按钮同一机制）。
    /// 不在仓里就催：那会让默认输出提前切过去，等戴上耳机链路再折腾一次，有些播放器（如 Apple Music）会哑掉。
    /// </summary>
    private void StartAudioNudge(ulong address)
    {
        if (address == 0 || !IsEnabled || !IsAudioNudgeEnabled)
            return;

        var seq = Interlocked.Increment(ref _connectSessionSeq);
        _budsTakenOut = false;

        _ = Task.Run(async () =>
        {
            var kicks = 0;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                while (watch.ElapsedMilliseconds < 15000)
                {
                    if (Volatile.Read(ref _connectSessionSeq) != seq)
                        return;
                    if (!(_tracker?.IsConnected(address) ?? false))
                        return;

                    if (await BluetoothAudio.IsAudioEndpointActiveAsync(address).ConfigureAwait(false))
                    {
                        Logger.Info($"音频端点就绪：连接后 {watch.ElapsedMilliseconds} ms（催了 {kicks} 次）");
                        return;
                    }

                    if (_budsTakenOut
                        && Environment.TickCount64 - Volatile.Read(ref _budsTakenOutAt) >= AudioNudgeSettleMs)
                    {
                        kicks++;
                        var accepted = await BluetoothAudio.ReconnectAsync(address).ConfigureAwait(false);
                        Logger.Info($"催音频端点第 {kicks} 次（{(accepted ? "已受理" : "被拒")}，连接后 {watch.ElapsedMilliseconds} ms）");
                        await Task.Delay(900).ConfigureAwait(false);
                    }
                    else
                    {
                        await Task.Delay(250).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"音频端点观察失败：{ex.Message}");
            }
        });
    }
}
