# PhoneBox 控制契约 v1（P-02 / P-03 冻结稿）

状态：**工作稿，现处于待修订状态，不应视为用户已冻结的正式 v1 契约**。实现方按早先授权从两份改造方案点名的功能拟定了这一稿，表版本 `version=1`、帧字段 `cfgVersion="1"`；但用户后来明确“只要独立显卡，不要核显”，现有 GPU 展开规则（下节）与此不符。上传当前草稿时只能当作 WIP；需先修订为独显选择规则，再验收冻结。第一版不做跨版本协商；手机若在帧里看到不匹配的 `contractVersion`/`cfgVersion` 会清空数值并提示两端同步更新。

唯一可编辑源：[contracts/phonebox-control.v1.json](../contracts/phonebox-control.v1.json)。生成物：

- 电脑端编译期常量：[ControlContract.g.cs](../agent/PhoneBox.Agent/ControlContract.g.cs)
- 手机端编译进 WebView 的常量/标签/图标：[contract.js](../android/app/src/main/assets/www/contract.js)
- 生成命令：`node scripts/generate-contract.mjs`；`--check` 在测试中使用。

## 1. 编号总表

`STATE` 只展示当前帧字段，`VALUE` 可写一个整数数值，`ACTION` 是固定本地动作，`LIST` 对应状态里给出的可选项。编号不携带命令字符串。

| id | key | 类型 | 显示名 | 单位/输入 | 目标 |
|---:|---|---|---|---|---|
| 1 | `reading.cpu.usagePercent` | STATE | CPU 使用率 | % | `cpu.usagePercent` |
| 2 | `reading.cpu.packageWatts` | STATE | CPU 功耗 | W | `cpu.packageWatts` |
| 3 | `reading.cpu.packageCelsius` | STATE | CPU 温度 | °C | `cpu.packageCelsius` |
| 4 | `reading.memory.usedPercent` | STATE | 内存使用率 | % | `memory.usedPercent` |
| 5 | `reading.gpus.usagePercent` | STATE | GPU 使用率 | % | `gpus[].usagePercent` |
| 6 | `reading.gpus.watts` | STATE | GPU 功耗 | W | `gpus[].watts` |
| 7 | `reading.gpus.celsius` | STATE | GPU 温度 | °C | `gpus[].celsius` |
| 8 | `reading.gpus.dedicatedUsedMiB` | STATE | 显存已用 | MiB | `gpus[].dedicatedUsedMiB` |
| 9 | `reading.networkAdapters.sendKiBps` | STATE | 网络发送 | KiB/s | `networkAdapters[].sendKiBps` |
| 10 | `reading.networkAdapters.receiveKiBps` | STATE | 网络接收 | KiB/s | `networkAdapters[].receiveKiBps` |
| 101 | `master.volume` | VALUE | 系统音量 | 整数 0–100，默认值 0 / 步长 1 | 当前默认输出，主音量 |
| 102 | `master.mute` | ACTION | 静音开关 | 切换默认输出主静音 | — |
| 103 | `master.volumeUp` | ACTION | 音量 +5 | 上限 100 | — |
| 104 | `master.volumeDown` | ACTION | 音量 -5 | 下限 0 | — |
| 105 | `app.volume` | VALUE | 程序音量 | 0–100整数 + `target` | `audio.sessions[].id` |
| 106 | `app.mute` | ACTION | 程序静音 | `target` | `audio.sessions[].id` |
| 111 | `output.select` | LIST | 输出设备 | `target` | `audio.outputs[].id` |
| 201 | `wifi.enabled` | STATE | WiFi 状态 | 布尔或 `null` | `wifi.enabled` |
| 202 | `wifi.current` | STATE | 当前 WiFi | 字符串或 `null` | `wifi.current` |
| 203 | `wifi.networks` | LIST | 已知网络 | 每项 `{name, connected}` | `wifi.networks` |
| 211 | `wifi.enable` | ACTION | 打开 WiFi | — | — |
| 212 | `wifi.disable` | ACTION | 关闭 WiFi | — | — |
| 213 | `wifi.connect` | ACTION | 连接 WiFi | `target` | 已知网络名 |
| 214 | `wifi.disconnect` | ACTION | 断开 WiFi | — | — |
| 221 | `bluetooth.enabled` | STATE | 蓝牙状态 | 布尔或 `null` | `bluetooth.enabled` |
| 222 | `bluetooth.connected` | STATE | 已连接蓝牙 | UI 从设备清单汇总 | `bluetooth.devices[].connected` |
| 223 | `bluetooth.devices` | LIST | 已配对设备 | 每项 `{id, name, connected}` | `bluetooth.devices` |
| 231 | `bluetooth.enable` | ACTION | 打开蓝牙 | — | — |
| 232 | `bluetooth.disable` | ACTION | 关闭蓝牙 | — | — |
| 233 | `bluetooth.connect` | ACTION | 连接蓝牙设备 | `target` | `bluetooth.devices[].id` |
| 234 | `bluetooth.disconnect` | ACTION | 断开蓝牙设备 | `target` | `bluetooth.devices[].id` |
| 301 | `system.shutdown` | ACTION | 关机 | `confirm: true`；UI 4 秒内连点两次 | — |

全部 32 条（10 STATE 读数 + 4 其它 STATE + 2 VALUE + 3 LIST + 13 ACTION）精确值、标签、图标以 JSON 为准；上表用于评阅。图标名是本地 `icons.js` 的固定键，无外部图标/字体请求。WiFi/蓝牙的 LIST/ACTION 条目也还是旧工作稿：最新需求要的是 Win11 风格的当前连接/信号、附近可见 WiFi 列表、已保存网络切换；蓝牙类似。该变化会调整/新增这些编号与状态字段，当前草稿不可当作最终协议。

## 2. `pc` 段：10 条路径，实例展开

`pc.cells` 每格是 `{id, instance, name, value}`；`value` 是 Argus 刚采样出的 number，**或 `null`**。

1. 标量固定 1–4：`cpu.usagePercent`, `cpu.packageWatts`, `cpu.packageCelsius`, `memory.usedPercent`。
2. **待修订的旧规则（不是最新需求）**：当前草稿把 `gpus[]` 的**每个实际元素**都展开 5–8 四格（当时为凑验收口径文字里的“真机 14 格”）。用户已明确要的是**独立显卡，不是 CPU 核显**；因此最新目标应为从 Argus `gpus[]` 中选出独立显卡（需检查设备类型/显存等可辨识字段，不能简单取第一个或拿核显充数），只展开该独显的 4 项。若目标机没有可用独显，应显示 `--`/不可用，而不是回退显示核显或把核显当独显。由此“真机 14 格”的旧口径作废：4 个 CPU/内存标量 + 1 张独显×4 + 1 网卡×2 = 10 格才是新预期；待确认后更新契约再改代码。
3. `networkAdapters[]` 的每个实际元素展开 9–10 两格，`instance="adapter:{index}"`，`name` 取 `name`。
4. 数字为 `null`/缺失/类型不对 → `value:null`，绝不转 0。真实的 `0.0` 仍是 `0.0`。
5. 数组字段本身缺失或类型不对 → 为该数组对应的每条路径各放一个 `instance=""`、`name=""`、`value:null` 的占位，保证手机能看到 `--`。数组存在但为 `[]` → 该数组没有实例，不编造格子。
6. Argus 子进程不可用/错误/超时/无法解析 → `pc.available=false, sampledAt=null`，`cells` 是 1–10 各一条 `null` 占位；**不保留上次读数**。恢复后同 `sampledAt` 的新有效帧会重新上线。

旧工作稿样例顺序：`[1,2,3,4, 5,6,7,8(gpu0), 5,6,7,8(gpu1), 9,10(adapter0)]`。`instance` 按 Argus 返回顺序计；最新独显目标下只保留被识别为独显的那一张的 4 项，若无法识别独显则四格为 `--`，不展示核显数据、不携带旧值。

单位来自契约而不是 Argus（MCP 没有独立 unit 字段）；字段名自带单位（`packageWatts`, `KiBps`, `MiB` 等）。采样去重用 `sampledAt`；每秒一次的状态帧只是在重复展示上一采样时保持同一 `pc.revision`，不代表 Argus 每秒产新样本。

## 3. 完整状态帧

`GET /api/state` 和 SSE `event: state` 的 `data:` 都使用同一对象；JSON camelCase。

```json
{
  "ts": 1798382875305,
  "host": "DESKTOP-EXAMPLE",
  "agentVersion": "0.14.0",
  "cfgVersion": "1",
  "contractVersion": 1,
  "pcId": "64位小写sha256证书指纹，与配对id相同",
  "pc": {"available": true, "sampledAt": "2026-12-27T22:40:01+08:00", "revision": 2, "cells": [{"id": 1, "instance": "", "name": "", "value": 4.5}]},
  "audio": {
    "available": true,
    "master": {"volume": 37, "muted": false},
    "outputs": [{"id": "端点id", "name": "扬声器", "volume": 37, "muted": false, "default": true}],
    "sessions": [{"id": "会话实例id", "name": "音乐", "pid": 42, "volume": 33, "muted": false}],
    "error": null
  },
  "wifi": {"available": true, "enabled": true, "current": "Home", "networks": [{"name": "Home", "connected": true}], "error": null},
  "bluetooth": {"available": true, "enabled": true, "devices": [{"id": "001122334455", "name": "耳机", "connected": false}], "error": null}
}
```

`audio.sessions` 只列活跃（正在出声）会话；`audio.outputs` 是活动渲染端点，`default` 标默认输出。`audio.available=false` 时 `master:null`、数组为空、UI 显示 `--`/不可用。WiFi/蓝牙 `enabled` 也可为 `null`（不可读）；`available=false` 表示本机不可读取/控制。`error` 是固定短码，不把系统错误原文透传手机。没有 `update`、`widgets`、布局或凭据字段。

## 4. 编号请求

`POST /api/run/{id}`，`id` 必须是契约数字；附加输入用 query：

```text
POST /api/run/101?value=64
POST /api/run/105?target=session%3Amusic&value=55
POST /api/run/111?target=out-hdmi
POST /api/run/213?target=Cafe
POST /api/run/301
```

这是保留原 Android `MainActivity` 原生代理形状：它转发 method + path + query，不转发 WebView 请求体。`value` 可解析为有限 double 后，后端只接受 0–100 的整数；`target` 最长 1024（WiFi 名 256），只是已有状态中的不透明 id，由电脑端执行器再次核对是否存在。`target` 不写进编号；编号表不因设备而变。成功 `{ "ok": true }` 并 `StateSignal.Poke()`；未知编号 404 `unknown-id`，输入错误 400，操作失败/不可用 409（`ok:false,error:"…"`）。电脑端永远不执行调用方传来的命令文本/路径/脚本。

`ACTION` `301` 是唯一破坏性动作。手机端有 4 秒内二次点击保护；后端只执行写死的 Windows `shutdown.exe /s /t 5`，没有参数入口、没有重启/睡眠/任意命令。

## 5. 状态传输与缓存

- `GET /api/stream`：`text/event-stream`，有变化或至少约每 1.5 秒 keepalive 发 `event: state\ndata: <完整帧>`；`ts` 是首字段。`StateFrameCache` 短暂合并同一版本帧，`StateFrameGate` 不重复发送内容相同的帧。控制成功后 `StateSignal.Poke()` 让当前流立即重建并发送。
- `GET /api/state`：同一帧的轮询/回显；Android 原生轮询和网页回退都可用。
- Agent 进程重启后 `ts` 持续增大；手机不靠 `ts` 做算术匹配，只用于忽略晚到的旧响应。切换电脑由 `pcId` 校验，旧电脑帧在选中新电脑后被忽略；原生 `selectPc` 重载 WebView 之前 UI 已清空全部数值。

## 6. 尚未在第一版实现的契约事项

- **表版本对齐协商**：本版只编译期同源 + 运行时不等即拒绝展示；不做旧手机兼容表。
- **ADB 精简工具 S-2**：按方案后置，清单/回退脚本待选项档启动后再定，不在本表。
- **三端拓展/Device Owner/上游更新策略**：封存或后置，不在本版。
