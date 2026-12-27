# 实现说明与取舍

## 1. 按批次对照

| 方案批次 | 本仓库结果 |
|---|---|
| 1 断公网外壳 | 配对链接改为唯一 `phonebox://pair?v=1…`；删除公网引导页、装机 QR、`appQr`/`/api/app/apk`、更新路由/DI/状态字段/设置前端、`setup.*` 自举；Android Manifest 移除 https host filter，`AgentLink.PairLink.parse` 与 `PairingClipboard` 只认自定义 scheme；相关 Android 测试更新。 |
| 2 瘦身生态 | 删除旧 agent、测试、widget/locale/www 资源，以及 tools/packaging/ios/dsh-plugin 等目录；无 MQTT/MailKit/SQLite/Zstd 运行时依赖。新手机页面无 widget 注册、无运行时布局下发、无外部 URL；提供编译期契约与小型静态页面。 |
| 3 Argus 垂直线 | `ArgusMonitor`（BackgroundService）→ `ArgusProcessClient`（唯一子进程）→ `ArgusRpcClient`（换行 JSON-RPC/MCP）→ `ArgusReadingsStore`（采样去重/失败清旧）→ `StateService` → SSE/状态。真机实读 14 格已验证。 |
| 4 编号与配对 | v1 契约生成 C#/JS；TLS 自签 ECDsa + 指纹、5 分钟一次性码、8 位短码、配对领取 `token` 响应形状与 Android `AgentLink.claim` 相容。手机端写死页面与编号映射，无 `/api/config`、`buildLayout`、`DEFAULT_CFG`、localStorage 布局缓存。 |
| 5 控制页 | 主音量用保留的 `AudioControl`；`WindowsAudioBackend` 用 NAudio 枚举活动端点/会话、切换默认输出、设置程序音量/静音；`ControlDeck` 将数字编号映射本地动作并 Poke。`WindowsSystemPower` 只写死关机。`WindowsWifiBackend` 与 `WindowsBluetoothBackend` 默认接入。手机页双页、手势、点、设置抽屉、关机二次点击齐备。 |
| 6 三台与验收 | 手机/桥接按任意多台已配对电脑循环展示指示点，上下切换；真实三台机抓包、真机扫码器、实测性能值、断电/WAN 隔离未做，需用户在目标局域网完成。 |

## 2. 需要你单独知情的实现偏差

方案 B-1 希望「只在原骨架上改三处，尽量保留所有其它实现代码」。这次为了能在这台没有 Android SDK、原工程庞大的机器上得到**真正可编译、可测试的产物**，做成了以下重建式裁剪，必须单列：

1. **Windows Agent 主体重写为最小组合根**。`Program.cs`、`RequestGate.cs`、`ConfigStore`、配对、状态服务是新的精简实现；不是把上游 3000 行 `Program.cs` 和 400 多个文件逐个修改。TLS 自签 ECDsa 20 年、证书 pin、固定 token 比较、一次性五分鐘码、8 位核对串、长流重查令牌、SSE 单帧缓存/去重均按原协议形状保留。
2. **保留的原代码是点名骨架文件或其核心**：`AudioControl.cs` 原样保留；`StateFrameCache.cs`/`StateFrameGate`、`StateParts.cs` 原样保留；`StateSignal.cs` 去掉仅 Media 使用的分支；Android `AgentLink`/`AgentStream` 保留并只改配对入口/地址范围（原生壳其余部分见下）。
3. **执行层 `ControlDeck` 为新写的最小类**，不是原 `ControlDeck` 音频分部原样复用。原 `ControlDeck` 与 `MediaMonitor`、录屏/收音、Spotify、Plex、按键、HLS 等大量未点名生态互相耦合，无法在删除生态后原样编译。新 `ControlDeck` 仍只负责数字 id → 本地音频/无线/关机动作，主音量读写委托给保留的 `AudioControl`。
4. **平台范围收为 Windows Agent + Android 手机**：上游 Linux/macOS/iOS Agent、ADB/USB 反向、多端和公网相关目录已删。方案说先做双端；这是按 Windows WLAN/Core Audio 目标做的实现，不是跨平台等价的 PhoneBox。
5. **Android 原生壳只完成了配对/页面资源的必要改动，未全量按 S-1 裁掉内部闲置类**。新界面注入 `window.onAgentStream` 通过保留的 `AgentStream` 收状态，发 POST 仅靠现有代理的 method/path/query；新 UI 不再调用旧 widget、更新、GitHub、剪贴板/麦克风等桥方法。但 `MainActivity.kt` 等仍保留大量旧桥接方法及其无用原生文件，Manifest 也保留部分上游服务/权限。它们在新 UI 下不可达且没有公网更新定时器，但不是“删到只剩点名需求”的最终状态。**本交付机没有 Android SDK，所以 Kotlin/Manifest 改动没有被 Gradle 编译或 Robolectric 测试。** 若要正式分发 APK，应先做这一步并继续精简原生壳。

如果 B-1 的「不新增架构改动、原类原样复用」是硬判据而不是实现指导，那么以上 1–5 就是需要你接受的偏差；不能把它写成已经完全按原骨架原地裁剪。

## 3. P-02、P-06 的决定

- **P-02**：用户明确授权我拟第一版并直接实现，因此 [CONTRACT-v1](CONTRACT-v1.md) 是正式 v1，不是占位。`version=1`，`cfgVersion="1"`；编号全部在源 JSON 里生成，无运行时配置下发。手机页面定义硬编码引用这些生成 id；不新增编号时只修改本地动作表和契约。
- **P-06**：用户说 WiFi/蓝牙动作不能由我在当前联网开发机上测试，否则可能断网；要写代码，放到最后，由用户在另一台机子上测。因此：
  - 已写 Windows 原生实现并默认接入正式启动，不用占位实现冒充完成。
  - 开发机只在 `--no-wireless` 开发模式下运行 Agent / 冒烟，`WindowsWifiBackend`、`WindowsBluetoothBackend` 的真实 P/Invoke、状态读取、开关或连接方法均没有被此会话调用；替身单测只验证编号路由和本地输入约束。
  - 真实硬件验证是待办，失败/不支持时 UI 会显示错误或禁用，不会报告假成功。

### 2.1 Windows WiFi 路径

`wlanapi.dll`：`WlanOpenHandle(2)` 一个长期客户端句柄，`WlanEnumInterfaces`，`WlanQueryInterface` `current_connection`（当前 profile）、`radio_state`（各 PHY 软件/硬件开关），`WlanGetProfileList`（只列已保存的配置，不扫描不写新配置），`WlanConnect`（按已保存 profile、infrastructure BSS），`WlanDisconnect`，`WlanSetInterface(wlan_intf_opcode_radio_state)`（每 PHY 设置软件无线开关）。读失败 → `available:false`，动作失败 → `operation-failed`，不发明成功。不读取/保存 WiFi 密码，不显示密码，不做新 WiFi 密码输入（方案明确不做）。

### 2.2 Windows 蓝牙路径

- `Windows.Devices.Radios.Radio.GetRadiosAsync` 找 `RadioKind.Bluetooth`；`Radio.RequestAccessAsync` + `SetStateAsync` 做整个蓝牙适配器开关。
- `BluetoothFindFirstRadio` / `BluetoothFindFirstDevice`（只问 remembered/authenticated/connected，**不 inquiry**）→ `BLUETOOTH_DEVICE_INFO` 的本次连接/配对状态；Id 为设备地址十六进制小写 12 位（不透明，仅供本机执行器回查）。
- 连接/断开按设备地址回查同一结构，用 `BluetoothEnumerateInstalledServices` 列出系统已为该已配对设备安装的服务，`BluetoothSetServiceState(ENABLE=1 / DISABLE=0)` 逐项启用/停用。不同蓝牙堆栈/设备可能只支持部分 profile；这是“尽量连接/断开系统已配对设备”的最佳努力，不是 Windows 设置面板的完整替代品。失败返回 `operation-failed`/`invalid-target`。真实结果必须由用户在目标机验证。

## 4. 安全与数据流

```text
Argus（本机只读 MCP stdio） ──每~1s get_overview──► ArgusProcessClient / Store
                                                                   │ sampledAt 新才替换
                                                                    ▼
Windows CoreAudio / WLAN / Radio ──快照──► StateService.Build() ──► StateFrameCache ──SSE──► phone
                                                  ▲                                           │
手机 UI ── POST /api/run/{数字}?value=&target= ──► ControlDeck ──► 固定本地动作 ──成功 Poke ───┘
电脑本机 127.0.0.1:8765 / ── QR/link/token ──► HTTPS LAN:8766 /api/pair/claim（仅一次）
```

- 本机 HTTP 只绑 loopback；Host 必须是 `127.0.0.1:port`/`localhost:port`，Origin 空或自身；其他远程地址/主机拒绝。设置页/静态预览只在 loopback 可拿。
- LAN TLS 只接受证书固定后的配对领取（POST，≤1 KB，无 Origin），或 `Authorization: Bearer <lan.token>` 的允许路径，且 Origin 必须空。Android 原生 UI 在 appassets origin 下走系统代理转发；普通网页不会被当成控制器。令牌常量时间比较；`/api/lan/rotate` 换新令牌后正在开的长流在下一轮立即取消。
- 证书 ECDsa P-256 自签 20 年落 `lan-cert.pfx`，无 SAN/不受公共 CA 信任是设计所需（Android 固定证书指纹，不靠公共 CA）；本机配置目录仅当前用户可写。QR 无 token；只有电脑本机设置页能启动新码。
- `AudioControl` 是原 COM 主音量；NAudio 只读枚举/设置会话，不下载声音。`WindowsAudioBackend` 对所有活动输出枚举活跃会话而不只看默认设备。
- 手机端读取只发相对同源 `/api`（WebView 用 `/agent/api` 由原代理转发），HTML/CSS/JS 无 CDN、外部字体、外链图片、分析、更新检查。设置页 `/api/lan` 不返回 token 本身。
- `StateSignal.Poke()` 在控制结果成功后触发，流立即发送；手机动作后还 `GET /api/state` 回读一次，避免流刚重连的延迟；两者都幂等。失败不 Poke。

## 5. 已知边界/后续

- 真机三台同时配对、自动发现/主动扫描的既有原生逻辑未改但未在无 WAN 路由器抓包；本机验证只覆盖单台真实 Argus 与模拟三台 UI 切换。
- 手机相机是否把 `phonebox://` 识别为可点链接取决于厂商扫码器；Graphene/原生相机可能只显示文本，App 内粘贴配对链接是设计兜底。Android 原生 `MainActivity` 的 intent filter 已支持该 scheme；旧 https filter 删除。
- Android Gradle 测试未跑；这是发布前必须补的门槛，不能把 xUnit/Node 绿说成 Android 已编译。
- 没有执行真实关机、关机倒计时取消、蓝牙/WiFi 动作、实际写入音量/切换输出。它们属于用户目标机验证；执行失败会明确回错，不静默报成功。
- 系统重启计时器/自动开机/异常提醒/新 WiFi 密码输入等明确不做的项没有被暗中加回。

## 6. 用户最新方向（2026-12-27 23:18 补充；以下均尚未实现）

上传的是**前端与功能的原型草稿**。下列方向晚于草稿，不得把上面的旧行为当作已满足这些要求：

1. **Android / 手机前端**：不要原 PhoneBox 那种适配不佳的旧前端；展示哪些东西由前端决定，前端还能调整功能大小/布局。当前草稿确实已换成独立的新手机页面（不是旧 `main.js`），但页面结构、字号/卡片大小仍是写死的，尚无用户可调尺寸/布局，不能算完成。
2. **Windows Agent 重建**：用户已接受“Agent 重建为最小实现”这个方向，不再要求机械保留原 `Program`/`ControlDeck` 代码。但仍需检查是否有严格分层，没有就重构。
3. **GPU 口径更改**：用户要的是**独立显卡**，不是 CPU 核显。当前草稿为了凑旧口径“真机 14 格”展开了全部 GPU，反而违反新要求，必须修订。
4. **WiFi / 蓝牙目标体验**：对标 Win11 的无线面板，而不是当前的“只列已保存 profile、布尔开/关”最小版。
   - WiFi：看当前连接、当前信号质量；点开后看到**可用 WiFi 列表**（包含能扫描到的附近网络），点一个已保存的已知网络可切换连接；不提供输入密码/新建 WiFi 配置。开关能力若保留要服从这一体验。
   - 蓝牙：类似 Win11——看到适配器状态、已配对/已连接设备，能连接/断开系统已配对设备；不在本版实现新设备配对流程。真实硬件行为受适配器/驱动/设备 profile 限制，需要用户另一台机子验证。
5. **音量体验**：对标 Win11 的声音面板：在手机界面右下角有常驻/易达的音量控制栏，直接显示当前电脑主音量；旁边的按钮点开一个类似“音量合成器”的弹层，里面按软件列出正在出声程序的独立音量/静音，并能看到当前输出设备、在音响/耳机等输出之间切换。当前草稿把音量、输出、程序音量摊在控制页卡片里，不是这个交互。

因此上传草稿后，下一轮工作应先围绕：修订需求与契约（尤其独显、Win11 风格状态字段）→ 架构分层 → 再做这些交互；不要在混乱基线上继续堆补丁。

## 7. 架构分层审视（截至当前草稿）

当前实现用了一些端口接口（`IWifiBackend`、`IBluetoothBackend`、`IAudioBackend`、`ISystemPower`），但**不是严格分层**：

- `Control.cs` 同时放契约结果/DTO、端口接口、WiFi/蓝牙状态模型、Windows 关机进程启动实现、不可用桩和应用服务 `ControlDeck`，并在成功时直接调静态 `StateSignal.Poke()`。应用层依赖静态通知、内联基础设施。
- `Audio.cs` 混放音频 DTO、端口、不可用实现、Windows CoreAudio/NAudio/P-Invoke 基础设施；`Wireless.cs` 混放无线模型与 Win32/WinRT 实现；`Argus.cs` 混放 MCP 传输、进程管理、payload 投影、存储、后台轮询应用服务。
- `StateService` 直接同步拉音频/无线后端并自行序列化边界模型；`Program.cs` 同时做参数、配置、证书、全部依赖构造、全部 HTTP 路由及 SSE 循环，是组合根和表现层混在一起。
- 手机端与 Windows 的共享契约通过生成器同源，这一条边界是清楚的；但后端内部没有清晰的“领域模型 / 应用用例 / 端口 / 基础设施 / HTTP 表现”依赖方向。

建议重构为：`domain`（纯契约、读数/状态模型，无 I/O、无 ASP.NET）→ `application`（取数投影、控制用例、状态组装、通知接口/事件；只依赖端口）→ `ports`（音频、无线、系统电源、Argus、时钟/通知）→ `infrastructure`（CoreAudio/NAudio、WLAN、WinRT/P-Invoke、Argus stdio、文件配置/证书）→ `presentation`（API/SSE/静态资源映射，纯适配）→ `Program`（只作组合根）；测试以 fake 端口驱动应用层，基础设施隔离编译/真机验收。是否需要此重构及目标边界需要与最新功能范围一起定稿。
