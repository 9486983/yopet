# AirPods 开盖弹窗插件（AirPodsPlugin）

打开 AirPods 耳机仓时，像 iPhone 那样在宠物气泡里弹出耳机界面。

## 效果

- **两只耳机都在仓里（盖开着）**：播放 360° 慢速旋转的 3D 模型动画（30fps 素材、6 秒一圈循环，
  跟渲染帧按时间取帧，不靠定时器刻度）；下方是「双耳合并电量环 + 充电仓电量环」。
- **有耳机被拿出仓**：动画停下，换成静态排列 —— 左耳、右耳、充电仓一字排开，
  下方是三个独立电量环，带 Ⓛ / Ⓡ / 🔋 标记与百分比，和 iPhone 弹窗一致。
- 充电中电量环里亮起闪电；电量不可用时显示 `—`。
- 耳机拿出仓后广播里可能不再携带充电仓 / 另一只耳机的电量，用本轮开盖期间缓存过的数值兜底，
  不会突然变成 `—`。
- 同一轮开盖期间持续收到的广播只原地刷新电量，不重播动画、不重复弹窗；
  **看到合盖广播后很快收起**（0.7 秒左右），只有收不到合盖信号时才按配置的停留秒数收起。
- 卡片下方有个 **「连接」按钮**（带蓝牙图标）：一点就把这副耳机连到电脑上（和 Windows 设置里那个连接按钮
  同一机制）；连上后按钮变成「断开连接」，再点就断开。连接状态是**事件驱动**的（`BluetoothDevice.ConnectionStatusChanged`），
  不管是在这里点、还是在系统设置 / 手机上切换，按钮都立刻跟着变（连上约 1~2 秒、断开约 0.1 秒）。
- **已连接时单击宠物**：弹出同一个 AirPods 页面（按「收起等待时间」自动收起，期间的广播只刷新电量不延长）。
  没连接时单击照常（挥手 + 其它插件的响应），不会抢别人的单击气泡。
- **放回仓合盖后自动断开**：看到「耳机在仓 + 合盖」的广播后约 1.2 秒（给「合上又马上开盖」留反悔时间，
  期间开盖 / 取出就取消）主动发 `IOCTL_BTH_DISCONNECT_DEVICE` 断开蓝牙。实测 AirPods 自己拖约 24 秒才断链路，
  而系统在断开瞬间就会把默认输出切回其他音响——这样切回去不用干等。
- 气泡标题 `🎧 耳机名称`，默认取系统里已配对耳机的名字（去掉 ` - Find My` 后缀；按型号换算成配对设备的
  经典地址再匹配，配了两副耳机时各显示各的名字），可在配置里覆盖。

### 支持型号

| 型号 | 表现 |
|---|---|
| AirPods 第 3 代（`0x2013`） | 3D 旋转动画 + 静态排列（内嵌 `airpods3_*` 素材） |
| AirPods 第 1 代（`0x2002`）/ 第 2 代（`0x200F`） | 3D 旋转动画 + 静态排列（两代外观相同，共用 `airpods1_*` 素材） |
| 其它 AirPods / Beats | 矢量绘制的耳机与充电仓（无旋转） |

## 配置

这个插件**不提供设置页**（面向普通用户，默认行为就是最合适的）。下面这些键只从配置文件读
（`%APPDATA%\yopet\config.json` 的 `PluginValues` 里，改了以后重启 yopet 生效），留作调试 / 自定义用：

| 键 | 说明 | 默认 |
|---|---|---|
| `airpods_enabled` | 启用开盖弹窗 | `true` |
| `airpods_name` | 弹窗标题显示的耳机名称，留空自动识别 | 空 |
| `airpods_click_page` | 已连接时单击宠物弹出 AirPods 页面 | `true` |
| `airpods_auto_disconnect` | 放回仓并合盖后自动断开蓝牙（声音立刻切回其他音响） | `true` |
| `airpods_duration` | 看不到合盖广播时，多久没有广播就自动收起（2–60 秒）；也是「单击宠物」页面的自动收起时间 | `5` |
| `airpods_rssi` | 信号强度阈值 dBm（−100 ~ −30），低于它的广播忽略，避免被旁边别人的耳机误触发 | `-75` |
| `airpods_audio_nudge` | 连上后催 Windows 早点建好 A2DP 音频端点（声音更快切到耳机） | `true` |

另有一个调试用的 Api 动作 `airpods_preview`（不在右键菜单显示），可经 MCP 触发预览：
`mode=spin`（仓内旋转）/ `mode=arranged`（取出后排列）；`model=3`（默认）/ `1` / `2` 选素材组；
`connect=idle|connecting|connected|disconnecting|failed|unavailable` 指定「连接」按钮显示成什么状态（看样式用）。

## 结构

```
AirPodsPlugin/
├── AirPodsPlugin.cs            插件入口（partial）：常量、字段、InitializeAsync 装配、CleanupAsync
├── AirPodsPlugin.Config.cs     配置开关读取（不进设置页，这些键只在配置文件里）
├── AirPodsPlugin.Session.cs    广播会话：开盖/合盖判断、电量缓存、合盖自动断开、音频端点催办
├── AirPodsPlugin.Popup.cs      弹窗：气泡显示/刷新、单击宠物认领与页面、命名与日志文案
├── AirPodsPlugin.Connect.cs    「连接 / 断开」按钮动作与连接状态回调
├── AirPodsPlugin.Preview.cs    调试预览 Api 动作（airpods_preview）
├── PluginModule.cs             [ModuleInitializer] 注册 ALC 解析器：从 plugins/deps 按需加载依赖
├── Core/
│   ├── AirPodsProtocol.cs      Apple 邻近配对广播（0x07，27 字节）解析 + 型号表
│   ├── AirPodsViewState.cs     卡片渲染用的合并状态（当前广播 + 本轮缓存）
│   ├── AdvertisementWatcher.cs 进程内 BLE 广播监听（WinRT BluetoothLEAdvertisementWatcher）+ 已配对设备枚举
│   ├── AirPodsConnectionTracker.cs 插件级连接状态跟踪（每副 AirPods 一个常驻监听）
│   └── BluetoothAudio.cs       已配对耳机的连接 / 断开 + 连接状态实时监听（KS ONESHOT_RECONNECT / IOCTL_BTH_DISCONNECT_DEVICE / ConnectionStatusChanged）
├── Views/
│   ├── AirPodsBubbleCard.cs    门面：按型号选 3D 卡片或矢量卡片 + 下方「连接 / 断开连接」按钮
│   ├── ConnectPill.cs          通栏胶囊「连接 / 断开连接」按钮（按状态换配色、文案、转圈和按压反馈）
│   ├── AirPodsModelCard.cs     1/2/3 代的 3D 卡片：旋转动画 ↔ 静态排列切换
│   ├── AirPodsVectorCard.cs    其它型号的矢量卡片
│   ├── BatteryBadge.cs         电量环（Arc + 充电闪电 + 百分比 / ⓁⓇ🔋 标记）
│   ├── AirPodsAssets.cs        内嵌产品图资源加载（按型号家族取素材；旋转图集 → 180 个 CroppedBitmap）
│   └── HardwareArt.cs          矢量画的耳机与充电仓
└── Resources/                  内嵌素材（PNG，编译进 dll）
    ├── airpods3_spin.png       第 3 代旋转动画图集 5292×1470（180 帧，18×10，每帧 294×147）
    ├── airpods3_bud_l.png / airpods3_bud_r.png / airpods3_case.png   第 3 代静态排列素材
    ├── airpods1_spin.png       第 1/2 代旋转动画图集（同尺寸）
    └── airpods1_bud_l.png / airpods1_bud_r.png / airpods1_case.png   第 1/2 代静态排列素材
```

## 实现要点

### 进程内监听 BLE（winrt）

BLE 广播监听用的是 WinRT 的 `BluetoothLEAdvertisementWatcher`，需要带 Windows TFM 的目标框架，
所以这个插件工程是 `net10.0-windows10.0.19041.0`（其它插件是 `net10.0`；宿主加载不受影响）。
WinRT 投影程序集 `Microsoft.Windows.SDK.NET.dll`、`WinRT.Runtime.dll` 不进主程序目录，随插件放在
`plugins/deps/`（`installer/pack.ps1` 会把插件输出里宿主没有的 dll 自动拷进 deps），由
`PluginModule` 的解析器在插件自己的 ALC 里按需加载（和 EbookReaderPlugin 加载 Epub 依赖同一套做法）。

有一个坑：**不能用 `async/await` 包 WinRT 异步调用**。编译器生成的异步状态机会把
`IAsyncOperation<T>` 之类做成字段，宿主加载插件时用 `Assembly.GetTypes()` 扫描插件类型，
解析不到 WinRT 投影程序集就会抛 `ReflectionTypeLoadException`，整个插件加载失败。
所以已配对设备枚举走 `IAsyncOperation.Completed` 回调，让 WinRT 类型只出现在方法体里。
（同理，其它方法里 WinRT 类型都只用作局部变量，不在字段 / 属性 / 公开签名上。）

广播事件在后台线程触发；`AdvertisementWatcher` 在蓝牙被关掉 / 适配器重置导致监听被系统停止时，
3 秒后自动重开。

### 「连接」按钮（Core/BluetoothAudio.cs）

和 Windows 设置里那个「连接」按钮走的是同一个机制：给这副耳机的**蓝牙音频内核流（KS）过滤器**
发 `KSPROPSETID_BtAudio`（`7fa06c40-b8f6-4c7e-8556-e8c33a12e54d`）的 `ONESHOT_RECONNECT`(0) 属性。

找哪副耳机：**AirPods 广播里是随机轮换的私有地址**（每次开盖都不一样，和系统里配对的经典地址对不上），
所以用广播里的 Apple 型号 ID（`0x2013` 等）去 PnP 设备实例名里对型号，拿到系统里那台设备的经典地址：
`BTHENUM\{0000110b-…}_VID&0001004C_PID&2013\7&…&0&F84D894879A3_C00000000`
（`cfgmgr32` 的 `CM_Get_Device_ID_List("BTHENUM")`，按 `PID&xxxx` + 尾部地址解析，缓存 3 秒）。
同一型号配了两台时目前取第一台。

拿到经典地址后：WinRT AEP 查询（`DeviceInformation.FindAllAsync(BluetoothDevice.GetDeviceSelectorFromPairingState(true), …)`
带 `System.Devices.Aep.ContainerId / DeviceAddress`）拿到已配对设备的**容器 ID** →
枚举音频端点（Core Audio `IMMDeviceEnumerator`），取容器 ID 相同的端点的 `IDeviceTopology` →
`IConnector.GetDeviceIdConnectedTo` 得到 KS 过滤器设备 ID → `IKsControl.KsProperty` 发重连。
（`BluetoothSetServiceState` 在 Windows 11 上对已装好的音频服务只会返回 `E_INVALIDARG`，不能用来重连。）

断开走另一条路：给本地蓝牙无线电发 `IOCTL_BTH_DISCONNECT_DEVICE`（`DeviceIoControl`，
错误 `ERROR_DEVICE_NOT_CONNECTED` 也当作成功）。

连接状态（按钮显示「连接」还是「断开连接」）由 `BluetoothConnectionMonitor` 实时监听：
`BluetoothDevice.FromBluetoothAddressAsync(经典地址)` → `ConnectionStatus` +
`ConnectionStatusChanged` 事件，连上 / 断开那一刻立刻回调更新按钮，不轮询、不等下一次广播。
`Core/AirPodsConnectionTracker.cs` 把这些监听提升到插件级（对每副已配对 / 广播里见过的 AirPods 常驻跟踪），
弹窗的按钮和「单击宠物」共用同一份状态。

### 已连接时单击宠物 → AirPods 页面

走事件池的**认领型处理器**（SDK：`IPluginEvents.RegisterClaim(EventNames.PetClicked, Func<bool>)`）：
`PluginEventPool.Publish` 会先按注册顺序询问认领型处理器，返回 `true` 表示这次事件被它接管，
普通订阅者（比如「系统资源监控」的单击气泡）这次就不再调用；没连接时返回 `false`，单击照旧。
认领型注册不参与独占通道冲突统计，所以不会弹「事件冲突」提示。

页面用最近一次广播的状态（`_lastViews` 按设备地址记）；连上了但还没收到过广播（开机就连着、没开过盖）时
用 PnP 的型号信息做一个电量未知的占位卡片。收起方式：`airpods_duration` 秒后自动收，
期间到达的广播只刷新内容（把剩余时间传给 `ShowBubbleContent`），不会把收起时间往后拖。

### 连接后催音频端点就绪

实测「蓝牙 ACL 连上 → Windows 把 A2DP 音频端点拉起来」要 7~13 秒，系统要等端点 ACTIVE 才切默认输出。
`StartAudioNudge` 在耳机**取出仓之后等 2.5 秒**（给戴上耳机/入耳检测留时间）再每 0.9 秒检查一次
（`BluetoothAudio.IsAudioEndpointActiveAsync`），没就绪就用 `ONESHOT_RECONNECT`（和「连接」按钮同一机制）
催一下——实测「连接 → 端点就绪」从 8~13 秒缩到 4~5.5 秒（取出后 1 秒左右就绪）。
两个时间条件都不能少：在仓里就催、或刚取出就催，默认输出会在戴稳之前切过去，
入耳检测再动一次链路时 Apple Music 会哑掉（游戏会自己重建输出所以没事）。可以用 `airpods_audio_nudge` 关掉。

### 素材提亮

原始素材是按深色界面渲染的，机身平均只有 `#C8` 左右，放在浅色主题的白色气泡上会显得发灰发暗。
生成素材时统一做了一次提亮：`out = c + (255 - c) * 1.05 * (c/255)^2`（只抬亮亮部，出音孔、网罩、缝线等暗部基本不动），
浅色 / 深色主题下都是干净的白色机身。

### 广播解析（Core/AirPodsProtocol.cs）

Apple 厂商数据（company id `0x004C`）里 `0x07` 开头的邻近配对包（27 字节）：

| 偏移 | 含义 |
|---|---|
| 0 | `0x07` 邻近配对 |
| 1 | 后续长度（`len - 2`，即 25） |
| 3–4 | 型号 ID（小端），如 `0x2013` = AirPods 第 3 代、`0x2014` = AirPods Pro 2 |
| 5 | bit2 两只都在仓；bit5 由左耳发出 |
| 6 | 低 4 位 = 当前耳机电量，高 4 位 = 另一只（0–10 表示 0%–100%，其余 = 不可用） |
| 7 | 低 4 位 = 耳机仓电量；bit4/5/6 = 当前耳机 / 另一只 / 仓在充电 |
| 8 | bit3 = 盖已合上（0 = 开着） |

触发逻辑：收到「两只都在仓且盖开着」的广播 → 弹窗（同一轮只触发一次）；收到「盖已合上」的广播或 20 秒无广播
→ 本轮结束，下次开盖重新弹。旋转态 / 排列态的切换看当前广播的 bit2（两只都在仓 → 旋转；有耳机拿出 → 排列）。

### 素材来源

旋转动画与静态图取自 [AirPodsDesktop](https://github.com/SpriteOvO/AirPodsDesktop)（GPL-3.0）的
`Source/Resource/Video/AirPods_3.avi`、`AirPods_1.avi` 与 `Source/Resource/Image/Still/AirPods_{3,1}/*.png`
（第 1 代与第 2 代外观相同，共用 `AirPods_1` 一套素材）。
原始 AVI 是洋红底（约 `#E900F5`），抽帧（每 2 帧取 1，共 180 帧 / 30fps）后用 alpha 抠像去掉背景、缩放到
294×147 拼成图集即得 `Resources/airpods{3,1}_spin.png`；三张静图沿用原素材（都做了上面的提亮）。
协议解析的位布局参考了该项目的 `AppleCP` 定义。

## 构建

`dotnet build yopet.sln -c Release` 会一起编译本插件（工程已在解决方案中）。
打包脚本 `installer/pack.ps1` 会自动处理它的 windows TFM 输出，并把 WinRT 依赖放进 `plugins/deps/`。
