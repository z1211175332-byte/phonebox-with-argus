# PhoneBox · LAN Console

PhoneBox 的局域网裁剪版：一名用户在**同一局域网**内，用一台手机查看最多三台 Windows 电脑的 Argus 硬件读数，并控制音量、输出设备、按程序音量、WiFi、蓝牙和关机。

本仓库基于 [PhoneBox 0.13.3 `cd310688`](https://github.com/ersinkoc/phonebox) 的 MIT 源码，按 2026-12-27 的《改造方案·需求与验收口径》《改造方案·要修改的内容》重建。上游版权声明保留在 [LICENSE](LICENSE)。

> 当前状态：**可运行的 Windows 原型草稿，不是方案冻结版或最终验收版**。Windows Agent、设置页、新手机页面、契约工作稿与替身测试已经跑通；但用户后来又明确了 Win11 风格 WiFi/蓝牙、只显示独显、右下角音量弹出合成器、前端自定义尺寸/布局，以及严格分层重构等方向，**这些新要求尚未实现**。真实 WiFi/蓝牙动作与关机没有在本机按下；Android 原生壳未编译。具体见[测试与未验证项](docs/TESTING.md)与[实现说明](docs/IMPLEMENTATION.md)。

仓库不附带真实机器截图：开发期预览图含本机真实硬件型号，已在上传前审计中移除。界面已在浏览器中实际渲染验证，所有可用测试都是合成样本。

## 已经落地的轮廓

- **断公网分发与更新**：配对链接和二维码只使用 `phonebox://pair?v=1&…`，不再有公网 HTTPS 引导页；删除安装包二维码、`/api/app/apk`、`/api/update*`、后台更新检查、设置页的更新/装机区块；旧 `setup.*` 自举脚本和 dsh/iOS/其他平台目录已移出。
- **瘦身和重建**：旧的 widget 商店、数据源、运行时布局编辑器、ADB/剪贴板/麦克风等生态已移除。Windows Agent 从最小的 ASP.NET Core 入口重建，保留原 `AudioControl` 主音量、`StateFrameCache`/`StateFrameGate`、`StateParts` 和状态信号的骨架。
- **Argus 只读读数**：一个可复用的 `argus.exe --mcp` 子进程，约 1 秒轮询 `get_overview`，按 `sampledAt` 去重；`null`/字段缺失永远变成 `null` → 手机显示 `--`，失败清空旧值。
- **编译期契约 v1**：[契约源文件](contracts/phonebox-control.v1.json) 是唯一真源，[生成器](scripts/generate-contract.mjs) 同时生成 C# 与手机 JS；手机只发送数字 id、数值和不透明目标（会话 id、输出设备 id、已保存 WiFi 名、蓝牙地址）。没有任意命令、脚本、shell 路由。
- **安全网关**：本机设置只监听 `127.0.0.1` 并校验 Host/Origin；局域网只开 HTTPS，除一次性 `POST /api/pair/claim` 外只允许带 Bearer 配对令牌的 `/api/state`、`/api/stream`、`POST /api/run/{数字}`。ECDsa 自签证书指纹 pin、5 分钟一次性码、8 位人眼核对码、解绑轮换令牌均保留。长流每轮重查令牌。
- **手机界面工作稿**：这是新写的手机页面，不是保留原 PhoneBox 前端；每台电脑两页（参数 ↔ 控制），左右滑不循环；上下滑在相邻已配对电脑间直接切换（不循环），切换前先清空读数并忽略旧电脑迟到的帧；页底是电脑指示点 + 末尾设置入口。本地预览的熄屏测试是关闭流、后台 0 请求、重新可见后约 300 ms 重连。
- **控制页工作稿**：主音量、静音、±5、输出设备、按程序音量/静音、WiFi 开关/连接/断开、蓝牙开关/连接/断开、关机；关机需在手机界面 4 秒内连点两次。**这还不是你最新要求的 Win11 风格弹层交互。**

完整的编号、帧形状和边界解释在[控制契约 v1 工作稿](docs/CONTRACT-v1.md)。与方案的具体取舍/偏差、以及最新方向尚未完成的清单在[实现说明](docs/IMPLEMENTATION.md)。

## 运行 Windows Agent

要求：Windows 10/11 x64、.NET 10 SDK；要让读数可用，还需本机安装并运行 Argus 0.9.2+，在 Argus「设置 → AI 访问」开启访问（Agent 自动启动 `argus.exe --mcp`，无需配置外部服务）。

```powershell
dotnet restore agent\PhoneBox.Agent\PhoneBox.Agent.csproj
dotnet run --project agent\PhoneBox.Agent\PhoneBox.Agent.csproj
```

默认：

- 本机设置页：<http://127.0.0.1:8765/>（**只**在此 loopback 本机开放）
- 局域网 HTTPS：`https://<本机私有 IPv4>:8766`
- 配置和私钥：`%LOCALAPPDATA%\PhoneBox\config.json`、`lan-cert.pfx`（首次启动生成，权限限当前用户，不要提交）
- Argus：先找 `%ProgramFiles%\Argus\argus.exe`，再找 `PATH`；可在配置 `argus.executable` 或 `PHONEBOX_ARGUS_EXE` / `ARGUS_EXE` 指定。

打开本机设置页 →「生成配对链接」→ 手机相机扫码（若不识别自定义 scheme，用 App 连接设置里的「粘贴配对链接」）→ 核对 8 位指纹 → 手机向该 HTTPS 地址领取一次性令牌。手机界面在 App 的 WebView 中加载同一套内嵌静态资源；开发时可在本机设置页打开 `/panel/` 预览。手机端自动发现/主动扫描/选择已配对电脑的现有原生桥保留。

开发参数（不会改动用户设置）：

```text
--config <path>       指定本地配置（测试用）
--port <port>         本机 loopback 端口（默认 8765）
--lan-port <port>     覆盖 LAN HTTPS 端口（默认取配置 8766）
--no-lan              不开放局域网监听（仅本机预览）
--no-wireless         开发时把 WiFi/蓝牙后端换成明确的“不可用”，避免碰到本机无线网；正式使用不要加
--no-argus            不启动 Argus 轮询（读数显示 --）
--print-config        只打印解析后的配置路径
```

配置示例见 [config.example.json](config.example.json)：`lan.extraHosts` 仅接受 RFC 1918 私有 IPv4；`lan.port` 为 1–65535；`argus.pollMs` 为 1000–2000；`lan.token` 留空则自动生成 256 位令牌。旧大型 `config.json` 中未知字段会被忽略，只保留本版需要的 LAN/Argus 项。

## 构建与检查

```powershell
# 只构建 Windows Agent 到 dist/agent
powershell -File scripts\build.ps1

# 契约同步、Node 测试、.NET 单元测试
powershell -File scripts\test.ps1

# 已经构建的 Release Agent 的集成烟雾（另开一个终端，手动启动 Agent）
dotnet publish agent\PhoneBox.Agent\PhoneBox.Agent.csproj -c Release -r win-x64 --self-contained false -o dist\agent
$env:PHONEBOX_CONFIG = "$env:LOCALAPPDATA\PhoneBox\config.json"
node tests\integration\smoke.mjs
```

`scripts\build.ps1 -IncludeAndroid` 会在本机有 Android SDK 35 + JDK 17+ 时调用原 Gradle wrapper 组装 debug APK；本交付机没有 Android SDK，所以这步未运行。手机页面源文件在 [android/app/src/main/assets/www](android/app/src/main/assets/www/)，同一份也被嵌入 Agent 的 `/panel/` 预览，不存在第二份布局配置。

修改契约后必须运行 `node scripts/generate-contract.mjs` 重新生成 [ControlContract.g.cs](agent/PhoneBox.Agent/ControlContract.g.cs) 与 [contract.js](android/app/src/main/assets/www/contract.js)，两端一起重编译。`--check` 会拒绝陈旧生成物。

## 目录

```text
contracts/phonebox-control.v1.json     唯一编号契约源
scripts/generate-contract.mjs          C# / JS 生成器
agent/PhoneBox.Agent/                  Windows Agent（.NET 10）
agent/PhoneBox.Agent.Tests/            xUnit 测试
android/app/src/main/assets/www/       手机 WebView 界面（被 Agent 嵌入 /panel/）
android/…/AgentLink.kt, AgentStream.kt 保留的原生配对/发现/单长流/桥接壳
tests/web/nav.test.mjs                 Node 导航/契约测试
tests/integration/smoke.mjs            真实进程冒烟脚本
docs/                                  契约、实现说明、测试记录、截图
```

## 不是本版功能

公网访问/账号/公网部署、自动更新、应用商店分发、widget/UI 商店、历史告警、手机精简 ADB 工具（S-2 后置）、蓝牙配对/救急、三端并行收流、iOS/Linux/macOS Agent。实际测过的范围与仍需你在目标机验证的项目见 [docs/TESTING.md](docs/TESTING.md)。

## 许可

本 fork 沿用上游 **MIT**，见 [LICENSE](LICENSE)；新依赖的版权声明见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。仓库不包含密钥、证书、签名、构建产物或用户配置。
