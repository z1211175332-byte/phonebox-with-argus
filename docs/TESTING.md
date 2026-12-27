# 验证记录与未验证项

执行环境：Windows，.NET SDK 10.0.104，Node 26.13.1，Chrome/Playwright 仅作为开发机上的渲染/交互替身；本机有运行中的 Argus 0.9.2 可只读调用。真实 WiFi/蓝牙动作和关机按用户要求**未在开发机触发**。

## 1. 自动化套件

```powershell
node scripts/generate-contract.mjs --check
node --test tests/web/nav.test.mjs
dotnet test agent/PhoneBox.Agent.Tests/PhoneBox.Agent.Tests.csproj --no-restore
```

最后一次实跑（2026-12-27，交付前）：

- 契约生成物同步：退出码 0。
- Node `tests/web/nav.test.mjs`：**7 passed, 0 failed**。覆盖双页不循环、三台电脑相邻/端点不环绕、单台不切换、左/右/上/下判定、屏幕外/短距离/斜向/超时拒绝、滚动区仅允许横滑、生成 JS 与规范 JSON 完全一致。
- .NET xUnit `PhoneBox.Agent.Tests`：**50 passed, 0 failed**。覆盖见下。

### .NET 测试覆盖

| 文件 | 验证要点 |
|---|---|
| `PairingTests.cs` | `phonebox://pair` 仅 query、无 #/https/GitHub；字段保留；5 分钟单次、过期/重放/取消/十次错码拒绝；新码替换旧码；Svg 是本地无脚本的 QR。 |
| `ContractTests.cs` | JSON/C#/JS 同一表、32 个 id/key/label 唯一、全部类型合法、10 读数 id、生成常量文本一致；点名的控制存在、无 shell/cmd/script；关机有 confirm。 |
| `ArgusTests.cs` | 真实形状 2 GPU/1 网卡 =14 格，顺序/名称/值；null、缺失、错误类型都为 null，不将 0 当缺失；缺失数组占位与空数组不造实例；sampledAt 去重；失败清空；恢复/版本递增；MCP 握手/发送形状；isError/JSON-RPC error/畸形/EOF/超时均显式报错。 |
| `ControlTests.cs` | 每个控制编号路由；主音量整数/边界、上下 ±5 饱和、静音、程序音量/静音 target、输出选择、WiFi/蓝牙四条动作与 target、未知编号不触达任何后端、失败不 Poke、成功 Poke、关机只执行固定一次。 |
| `ConfigAndGateTests.cs` | token 自动生成/持久化/轮换、旧未知字段忽略、只保留 RFC1918 AC 地址并去重、参数解析；本机 loopback+Host+Origin；LAN TLS/令牌/允许路径、配对 claim 例外；旧 token 轮换后立即拒绝；拒绝响应也有安全头。 |
| `StateTests.cs` | 读数+音频/WiFi/蓝牙同一帧，含 ts/host/version/pcId、无 update/widgets；Argus 失败时占位；SSE 文本与去时字段；去重 gate 的 keepalive。 |
| `BoundaryTests.cs` | 运行时源码不含公网分发/更新/外部数据源主机或 `new HttpClient`、旧更新路径/安装 QR；手机资源只用相对同源 API；保留的兼容锚点（自定义 scheme、Poke、StateFrameCache、StateParts、`.pair-qrs`）仍在。 |

### 没有用自动化“成功执行”的真实动作

- 单测里的 `FakeAudio`/`FakeWifi`/`FakeBluetooth`/`FakePower` 全是内存替身。真实 `WindowsAudioBackend`/`WindowsSystemPower`/`WindowsWifiBackend`/`WindowsBluetoothBackend` 在应用默认路径实例化并成功编译，但当前测试会话没有让它们执行真实的切换/关机。只读 `StateService` 读到了本机 Audio 默认音量、6 个活动输出，Argus 14 格。

## 2. 真实进程集成冒烟（通过）

手工以临时配置启动构建出的 `PhoneBoxAgent.exe`：

```powershell
PhoneBoxAgent.exe --config <temp>\config.json --port 18965 --lan-port 18966 --no-wireless
$env:PHONEBOX_CONFIG = '<temp>\config.json'
$env:PHONEBOX_LOCAL = 'http://127.0.0.1:18965'
$env:PHONEBOX_LAN_PORT = '18966'
node tests/integration/smoke.mjs
```

**结果：ok=true**；真实 Argus 读到 `pc.cells=14`。脚本按顺序验证：

1. 本机 `/`、`/panel/`、模块资源 200；`/api/config`、`/api/update`、`/api/app/apk` 404；设置页不含 appQr/GitHub 安装内容。
2. `POST /api/pair/start` 真实返回 QR SVG、`phonebox://pair?v=1&pc=...`、无 `appQr/app`、8 位短码、5 分钟时限；链接无 https/#。
3. 无 token 的 LAN `/api/state` 403；错码 claim 403；正确码 claim 200 并拿 token；同一码重放 403；响应的 fingerprint/port/token 与本机 `/api/lan`、配置、证书一致。
4. 用 token 读 `/api/state` 200：`contractVersion=1`, `cfgVersion="1"`, pcId=证书指纹，读数/audio/wifi/bluetooth 同帧，无 update/widgets；`/api/config|update|app/apk|pair/start|lan` 即使有 token 在 LAN 端口都 403。
5. `/api/run/987654` 404；`/api/run/101?value=101` 和 `?value=not-a-number` 400。**没有发送成功的音量/网络/关机请求**。
6. HTTPS `/api/stream` 收到 `event: state` 同形状；调用本机 `/api/lan/rotate` 后旧 SSE 被关闭、旧 token 403、新 token 200。

（`--no-wireless` 只是开发保护；不带这个参数的正式启动默认用真实 Windows 后端。未被该参数影响的 Audio/Argus/配对/流路径照常走真实实现。）

## 3. 浏览器真实渲染（Playwright-core + 安装的 Chrome，通过）

开发机上用临时目录安装 `playwright-core`，以 headless Chrome 打开真实 Agent 页面，**没有把 playwright 写成产品依赖**：

- 390×844、触屏、中文、`http://127.0.0.1:18965/panel/`：收到真实 14 格，首屏参数页全部有值且无横向溢出；无 pageerror、无 console error。所有网络请求 origin 只有 `http://127.0.0.1:18965`。
- 切到控制页：显示真实主音量、6 个活动输出、未在出声会话的占位、WiFi/蓝牙不可用状态（因 `--no-wireless`）、关机按钮可用。开发期截图含真实 GPU 型号，已从待上传仓库移除；上述验证是当时真实浏览器对原型的运行结果。
- 设置页 1100×1050：LAN badge 已开启，实际生成本地 SVG QR，链接为 phonebox 自定义 scheme、倒计时约 5 分钟、不显示公共下载；无 console error；所有请求仅本机 origin。
- **多台电脑交互替身**：通过 `addInitScript` 给真实页面提供 `window.Android` 三台电脑桥（只替身手机原生壳/HTTP 动作，实际 JS 规则照跑），并拦截 `/api/run/**` 不发到真实执行器。验证：左右触摸滑 0↔1 边界不回卷；在控制内容区里竖滑被保留给滚动、不切电脑；参数页上滑按相邻电脑直接调用 `selectPc(pc-b)`→`pc-c`，端点不再动；切换瞬间所有读数变 `--`、旧电脑迟到帧被忽略、新电脑帧才填值；设置抽屉列出三台当前状态、选择另一台切回并调用 bridge、连接设置按钮调用 bridge；音量滑块/静音/HDMI/程序音量/程序静音/WiFi 断开与连接/蓝牙连接/关机发送的编号和 target/value 完全符合契约（101/102/111/105/106/213/233/212/232/301）；关机第一下无发送、第二下才发送一次；切后台清空全部可见读数并暂停。控件的滑扫没有误发请求（初始触摸滚动表面 actions 长度为0后才手动触发控件）。
- **熄屏/亮屏（本机浏览器预览）**：将页面置 hidden 后状态立即“已暂停 · 熄屏停流”，14 个值变 `--`；hidden 后继续观察 1.8 秒新增请求 **0**；恢复可见后仅 1 个新 `/api/stream`，延迟 **303 ms**，恢复 14 个实时值；无错误。Android 原生 `MainActivity` 原有的暂停停流/恢复重连生命周期代码保留，但本机无 Android 设备，没有在真机测 1 秒内重连。

这些浏览器脚本是交付前的临时开发验证，未加入仓库自动测试；可重复的版本见[README 构建与检查](../README.md)中的自动套件和 smoke。

## 4. 尚未验证 / 需要你在另一台机子做

### 必须由用户目标机验证（本机明确未做）

1. **WiFi**：打开/关闭适配器、连接一个已保存网络、断开当前网络。注意打开/关闭影响本机联网；应在隔离/可恢复的测试机做，失败时保留 Agent 日志（默认控制台日志），不要远程操作本机唯一网络出口而失去控制台。实现代码在 [Wireless.cs](../agent/PhoneBox.Agent/Wireless.cs)。
2. **蓝牙**：Adapter 开关、列出已配对设备、连接/断开已配对设备（耳机 A2DP/HFP 最值得测）。只能用代码审阅/替身单测预先检查，真实 `BluetoothSetServiceState` 的成功与否取决于目标机驱动/profile；失败应显示“操作未成功”而不是假成功。
3. **关机**：在一次性测试机或保存好工作后，手机控制页 4 秒内连点两次；应 5 秒后关机。本机没有执行 `shutdown.exe`。不要把重要电脑作为第一次验收对象。
4. **真实音量/静音/输出切换/按程序音量**：本机只读过真实音频状态；未改用户音量，所以真实写操作（尤其 PolicyConfig 切换默认输出）需在目标机走一遍并听/看结果。
5. **Android APK 构建与真机**：本机没有 Android SDK，未运行 Gradle/Robolectric。Kotlin 修改只做静态审阅：`PairingClipboardTest` 更新为新 scheme，其他旧测试可能仍断言旧行为/旧 bridge；先跑 `android\gradlew.bat testDebugUnitTest assembleDebug`（需要 SDK 35；可能需要网络下载 Gradle/依赖，属开发阶段）。原生壳还没有按 S-1 全量裁剪，详见实现偏差。
6. **三台真实电脑/私有 LAN 2.4/5GHz/WiFi 切换**：真机自动发现/扫描/切换的现有 Android 逻辑保留但未在真机验证；本机只有真实单台 Argus + 模拟三台 UI，不能代替抓包验收。

### 验收前还应补的实测（没有数据就不填）

- V-15 实测性能（帧时延、手机重连秒数等）：本机只有约 300 ms 本地浏览器模拟可见后重连，不是真机值。
- 无 WAN 路由器下抓包外部 DNS/连接 0：本机浏览器仅看到全部请求发往本机；没有做隔离路由抓包，因此不宣称已通过 N-01 真机验收。
- 手机相机对本 app scheme 的兼容性；不认则用 App 内粘贴配对链接兜底，不能写“已兼容所有扫码器”。
- V-11/V-12 半项真机成功回执、ADB 选配工具、V-14 回退脚本、三端/Device Owner 等按方案挂账。

## 5. 复现边界

开发机上有真实 Argus 进程及真实系统音频设备；测试时临时 Argus 样本含真实 Windows 机器名/GPU 型号，不应把该次临时样本提交。本次集成/浏览器测试自建的临时配置与预览目录已清理，仓库内不含构建产物和预览截图；仓库文本只含合成样本（如 `DESKTOP-EXAMPLE`、`192.168.x.x`、假名电脑），无本机证书、token、账号或真实 IP。`bin/obj/dist`、配置、证书、日志均被 `.gitignore` 忽略。原上游 Android 的 `android/app/src/androidTest/assets/tls-test-{cert,key}.pem` 是公开的测试夹具（证书 CN 为 `PhoneBox test fixture only`），不是本机生成的配对凭据。
