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
- 同一轮开盖期间持续收到的广播只原地刷新电量，不重播动画、不重复弹窗；关盖后停留几秒自动收起。
- 气泡标题 `🎧 耳机名称`，默认取系统里已配对耳机的名字（去掉 ` - Find My` 后缀），可在配置里覆盖。

### 支持型号

| 型号 | 表现 |
|---|---|
| AirPods 第 3 代（`0x2013`） | 3D 旋转动画 + 静态排列（内嵌素材） |
| 其它 AirPods / Beats | 矢量绘制的耳机与充电仓（无旋转） |

## 配置（设置中心 → AirPods 开盖弹窗）

| 键 | 说明 | 默认 |
|---|---|---|
| `airpods_enabled` | 启用开盖弹窗 | `true` |
| `airpods_name` | 弹窗标题显示的耳机名称，留空自动识别 | 空 |
| `airpods_duration` | 关盖后弹窗再停留多少秒（2–60） | `5` |
| `airpods_rssi` | 信号强度阈值 dBm（−100 ~ −30），低于它的广播忽略，避免被旁边别人的耳机误触发 | `-75` |

另有一个调试用的 Api 动作 `airpods_preview`（不在右键菜单显示），可经 MCP 触发预览：
`mode=spin`（仓内旋转）/ `mode=arranged`（取出后排列）。

## 结构

```
AirPodsPlugin/
├── AirPodsPlugin.cs            插件入口：配置、开盖会话判断、电量缓存、气泡弹出/刷新、调试 Api 动作
├── PluginModule.cs             [ModuleInitializer] 注册 ALC 解析器：从 plugins/deps 按需加载依赖
├── Core/
│   ├── AirPodsProtocol.cs      Apple 邻近配对广播（0x07，27 字节）解析 + 型号表
│   ├── AirPodsViewState.cs     卡片渲染用的合并状态（当前广播 + 本轮缓存）
│   └── AdvertisementWatcher.cs 进程内 BLE 广播监听（WinRT BluetoothLEAdvertisementWatcher）+ 已配对设备名枚举
├── Views/
│   ├── AirPodsBubbleCard.cs    门面：按型号选 3D 卡片或矢量卡片
│   ├── AirPodsModelCard.cs     AirPods 3 的 3D 卡片：旋转动画 ↔ 静态排列切换
│   ├── AirPodsVectorCard.cs    其它型号的矢量卡片
│   ├── BatteryBadge.cs         电量环（Arc + 充电闪电 + 百分比 / ⓁⓇ🔋 标记）
│   ├── AirPodsAssets.cs        内嵌产品图资源加载（旋转图集 → 180 个 CroppedBitmap）
│   └── HardwareArt.cs          矢量画的耳机与充电仓
└── Resources/                  内嵌素材（PNG，编译进 dll）
    ├── airpods3_spin.png       旋转动画图集 5292×1470（180 帧，18×10，每帧 294×147）
    └── airpods3_bud_l.png / airpods3_bud_r.png / airpods3_case.png   静态排列素材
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
`Source/Resource/Video/AirPods_3.avi` 与 `Source/Resource/Image/Still/AirPods_3/*.png`。
原始 AVI 是洋红底（约 `#E900F5`），抽帧（每 2 帧取 1，共 180 帧 / 30fps）后用 alpha 抠像去掉背景、缩放到
294×147 拼成图集即得 `Resources/airpods3_spin.png`；三张静图直接沿用原素材。
协议解析的位布局参考了该项目的 `AppleCP` 定义。

## 构建

`dotnet build yopet.sln -c Release` 会一起编译本插件（工程已在解决方案中）。
打包脚本 `installer/pack.ps1` 会自动处理它的 windows TFM 输出，并把 WinRT 依赖放进 `plugins/deps/`。
