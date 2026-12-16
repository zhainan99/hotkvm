# HotKvm

跨机热键键鼠与剪贴板共享。Windows server 抓取一套键鼠，经 TCP 发给 Windows 或 Linux 接收端；支持一个源机（以下称“台式机”）加两个远程槽位（默认名 `laptop`、`e5`），并可选用默认关闭的双向剪贴板同步（纯文本 + 静态 PNG 图片）。输入注入不依赖网络桌面协议；Linux 端剪贴板目前走 Wayland 的 `wl-clipboard`。

> **状态：预发布 / 偏自用。** v0.5 起连接前必须通过共享密钥的 HMAC 双向认证，但 TCP 载荷仍未加密、没有配对 UI；只应在可信的 WireGuard / Tailscale 网络中使用。公开下载或暴露到公网之前，请先读 [SECURITY.md](SECURITY.md)。

```
2.5G 键鼠 ──> 台式机 HotKvm server ──TCP 24810──> 笔记本 HotKvm client (Windows SendInput)
                                  └─TCP 24810──> E5 hotkvm-client (Linux uinput)

Ctrl+Alt+1 = 台式机   Ctrl+Alt+2 = 笔记本   Ctrl+Alt+3 = E5
```

## 需求口径（2026-12-16 定）

- 三台：台式机 Windows（输入源）、笔记本 Windows、E5 Linux。
- 直达热键切三台，一次只有一台接收输入；不做鼠标碰边，不要求三块屏同排。
- 最初版本只要求解锁后的普通桌面。锁屏/开机密码、UAC 弹窗、文件互传仍不做；纯文本剪贴板是 v0.2 起的可选功能，v0.3 扩为双向，v0.4 加上 PNG 图片，范围和开关见下。
- 另一套笔记本键鼠、E5/笔记本共用的双模键鼠保留备用。

## 目录

- `HotKvm.exe`：同一个可执行文件，Windows 上既当 server 也当 client。目标 framework 4.8、x64，单文件几十 KB，无第三方依赖。
- `Server.cs`：台式机端。低级键鼠钩子 + Raw Input 相对位移累积；热键在键盘钩子里先吃掉；鼠标压键/滚轮也从钩子转发。
- `Client.cs` / `Native.cs`：Windows 接收端，收到帧后 `SendInput` 注入。
- `Protocol.cs`：二进制小帧协议（Type 1 字节 + 定长负载；文本带 i32 长度，图片按 32 KiB 分块带总长/偏移/块长）。
- `client-linux.py`：E5 接收端，Python 标准库直接写 `/dev/uinput`，建一个虚拟键盘和一个虚拟鼠标；键鼠注入不依赖 Wayland 桌面接口，可选剪贴板用 `wl-copy` / `wl-paste`。
- `build.ps1`：用系统自带 csc 编译 `HotKvm.exe`。
- `tools/Probe.cs`：本机联调用的注入探针，不参与运行时。

## 安装位置与自启

Windows 两端可执行文件都在 `%LOCALAPPDATA%\Programs\HotKvm\HotKvm.exe`，计划任务以当前用户交互登录时启动，RunLevel Highest：

- 台式机：任务 `HotKvmServer`，动作 `HotKvm.exe server`，日志 `%LOCALAPPDATA%\HotKvm\logs\server.log`。
- 笔记本：任务 `HotKvmClient`，动作 `HotKvm.exe client laptop 100.64.0.1`（示例地址换成 server 的 Tailscale IP），日志 `%LOCALAPPDATA%\HotKvm\logs\client-laptop.log`。
- 台式机防火墙只对 Tailscale 网段 `100.64.0.0/10` 放开 TCP 24810。

E5：

- `~/.local/share/hotkvm/hotkvm_client.py`，systemd 用户服务 `hotkvm-client.service`，命令 `python3 hotkvm_client.py e5 100.64.0.1`。
- 运行用户在 input 组，有 `/dev/uinput` 写权限；虚拟设备名 `HotKvm Virtual Keyboard`、`HotKvm Virtual Mouse`。
- 查看：`systemctl --user status hotkvm-client`；日志：`journalctl --user -u hotkvm-client`。

## 手工运行

```
HotKvm.exe server [port] [bind-address]
HotKvm.exe client laptop 100.64.0.1 [port]
python3 ~/.local/share/hotkvm/hotkvm_client.py e5 100.64.0.1 [port]
```

默认端口 `24810`、默认只监听所有网卡的 IPv4；`server` 可传端口和绑定地址（例如只绑 Tailscale IP），client 的最后一位可选端口。三档热键固定为 `Ctrl+Alt+1/2/3`，对应槽位 `desktop/laptop/e5`，尚未做成可配置。

托盘图标右键可看当前目标、三端在线状态与协议版本、最近动态（异常或手动发送结果），也可手动切换目标、开关剪贴板同步、发送当前剪贴板或退出。Windows client 自动重连，间隔 1 秒；server 未连上的目标会让热键切换被拒绝并在托盘提示。

## 认证（v0.5 起必需）

- 同一份 **32 字节随机密钥**放在 server 和每个 client：Windows 默认 `%LOCALAPPDATA%\HotKvm\secret.key`，Linux 默认 `~/.config/hotkvm/secret.key`；可用环境变量 `HOTKVM_KEY_FILE` 指向别处。推荐用户私有权限（Linux `chmod 600`，目录 `700`）；别放进仓库或聊天记录。
- 生成示例：`python3 -c "import os; open('secret.key','wb').write(os.urandom(32))"`。缺失或长度不是 32 字节时程序拒绝联网并在日志写原因，不生成默认密钥、没有免认证开关。
- 握手：client 发 `Hello(name)` → server 发 32 字节随机 `AuthChallenge(15)` → client 回自己的 32 字节随机数 + `HMAC-SHA256(K, "HotKvm-Auth-v1|client|name|Ns|Nc")`（`AuthResponse(16)`）→ server 常量时间比较通过后回 `AuthOk(17)` + server 侧 HMAC → client 验过才发 `ClientInfo` 并进入正常帧。每次连接新随机数，不传密钥本身也不传可重放的固定口令。
- v0.5（线协议 v5）与 v0.4 及更老版本**不互通**：旧 client 过不了新 challenge，新 client 也拒绝旧 server。升级需三端一起换；回滚也要整组回滚。密钥/证明不写日志。

## 版本与连接活性（v0.5）

- 应用版本 `0.5`，线协议版本 `5`。认证通过后 client 发 `ClientInfo`（线版本 + 能力位）。只有认证成功并上报 `ClientInfo` 的连接才进入槽位、派发输入或剪贴板；v0.4 及更老版本不再兼容。
- server 每 2 秒发 `Ping`；新 client 回 `Pong`。自报过 `ClientInfo` 的 client 若超过 8 秒没有任何回音，server 关闭该连接；若它是当前目标，立即按断线处理回到台式机。旧 client 不参与回音超时，仍靠写入失败/断开发现。
- 能力位：`0x01` 收下行文本、`0x02` 回传文本、`0x04` 收下行图片、`0x08` 回传图片。Windows 两端是 `0x0F`；Wayland 下有 `wl-copy` / `wl-paste` 的 E5 也是 `0x0F`。托盘里的 `v5` 是线协议版本，服务器 tooltip 的 `v0.5` 是应用版本；认证失败不会出现在在线列表。最近动态只记“谁断开了/写入失败/未连接/手动发送”等事件，不记键值。

## 剪贴板（v0.4，默认关闭，双向文本 + PNG）

- 台式机托盘右键“同步剪贴板（文本 + PNG，仅当前目标）”勾选即开，默认关，三端共用一个开关（v0.4 起同一开关也管图片）。开启后 **台式机 → 目标** 有两个时机：① 台式机剪贴板变化（150ms 去抖）；② 切到笔记本/E5 且目标激活后约 150ms 推当前台式机剪贴板。所以“台式机上复制 → Ctrl+Alt+2/3 切过去粘贴”可用。切到台式机本身不发送，也不弹历史；取消开关即停掉两端监听和尚未发送的更新。
- **目标 → 台式机**：server 只给“当前激活且自报 `0x02`”的 client 发 `ClipboardMode(on)`；切走或关闭开关发 `ClipboardMode(off)`。目标只在 on 时监听本机剪贴板变化（Windows 150ms 去抖；E5 用 `wl-paste --watch`），把新复制的 UTF-8 文本用上行帧回传，server 校验仍是当前目标且开关仍开后写台式机剪贴板。仅仅开启模式或切过来时已有的旧剪贴板不会回传；非当前目标或关闭后迟到的帧直接丢弃。
- **图片（v0.4）**：剪贴板变化时纯文本优先；没有非空文本再取图片。Windows 用 `Clipboard.GetImage()` 读位图并统一编码成静态 PNG；E5 只读 `image/png` MIME。双向上限 8 MiB（PNG 字节数），空/超限/非 PNG 跳过。传输按 32 KiB 分块（`total, offset, len, data`，服务端→端 `13` / 端→服务端 `14`），发送在后台线程逐块走现有写锁，键鼠帧可以穿插，不会为传一张图卡住输入钩子；接收端按偏移连续重组，新偏移 0 重新开始，缺口/越界丢半截。接收端 Windows 用 `Clipboard.SetImage()`，E5 用 `wl-copy --type image/png`。GIF 动画、JPEG 原样保留不保证，统一成静态 PNG。
- 防回声：文本两端都记住刚应用内容的 SHA-256 + 时间，2 秒内同哈希不再回传；图片在 Windows 用 `GetClipboardSequenceNumber()` 对比“自己刚写入后”的剪贴板序号，E5 用 PNG 的 SHA-256 + 2 秒；用户很快复制另一张不同图片也会正常回传。E5 watcher 还按“上次看到的本机内容指纹”去重，进程启动或重新开启时的旧剪贴板事件只记作基线，不回传。手动“发送当前剪贴板到当前目标”不受自动开关与回声窗口影响，仍受目标在线/能力/大小限制；开启开关本身不立即推一次。
- 大小与隐私：文本只取 UTF-8 纯文本，上限 256 KiB；台式机与 Windows 笔记本对文本和图片都先看系统剪贴板排除标记 `ExcludeClipboardContentFromMonitorProcessing`、`CanIncludeInClipboardHistory`、`CanUploadToCloudClipboard`、`Clipboard Viewer Ignore`，任一出现一律不发（宁严勿松；没有标记的敏感内容识别不了）。E5 回传只读明确声明的文本/PNG MIME，类型里含 `secret` / `password` / `keepass` 的跳过，这是尽力而为，不等于完整的密码管理器识别。
- Windows 两端都在 UI 线程用 `Clipboard.GetText/SetText/GetImage/SetImage`；E5 经 `wl-copy` / `wl-paste`。E5 没有 `wl-copy` 或 `WAYLAND_DISPLAY` 时不自报接收能力；没有 `wl-paste` 时只收不发。不保留剪贴板历史，不写剪贴板正文到日志，只记“已发送/已写入/跳过原因 + 类型/字节数”。TCP 载荷加密仍依赖 Tailscale/WireGuard 等下层；v0.5 自身只做双向认证，不做传输加密。文件、富文本、历史、多目标广播均未做。

## 工作原理要点

- server 在目标为台式机时完全不拦截输入；切到远程后低级鼠标钩子吞掉全部鼠标事件，相对位移由 `WM_INPUT` 的 `lLastX/lLastY` 提供，不会每动一次就把台式机光标拉回中心，因此没有 Deskflow 1.27 Windows server 的残留运动/回弹问题。
- 键盘钩子始终观察物理按键。`Ctrl+Alt+1/2/3` 在按下数字时触发切换，并被消耗掉；切换时给旧目标补 modifier key-up，避免 Ctrl/Alt 卡在对面。热键释放的修饰键按旧目标状态决定放回本机还是吞掉。
- 软件注入的输入只留在台式机：键盘/鼠标钩子看到 `LLKHF_INJECTED` / `LLMHF_INJECTED` 时不拦截、不触发热键、不转发；Raw Input 里 `hDevice` 为空的移动（如 `SendInput`）同样不转发。台式机上跑 DSH 电脑控制或宏时，即使当前目标是笔记本或 E5，也不会抢输入、切目标或把自动化操作送过去。
- 切换目标时 server 给旧目标补发已转发的按键和鼠标按钮抬起；接收端在激活、断线或退出时也会释放自己仍按下的键和按钮（Windows、E5 两端一致），避免切机或断线后粘键、拖拽卡住。
- Windows 注入按扫描码发键盘事件，正常走 Windows 输入法；E5 按 Windows VK 映射 Linux KEY_*，经 uinput 进 libinput/Hyprland。
- 右 Shift 特殊处理：Windows 低级钩子会给它带 `LLKHF_EXTENDED`，但用 `KEYEVENTF_EXTENDEDKEY` 重放会让它不再充当 Shift（中文输入法下 `Shift+/` 只剩顿号）。Server 和客户端注入两处都把它归一成普通扫描码 `0x36`。
- 鼠标移动是相对量；客户端会吃自己的鼠标加速，因此不保证两台像素 1:1，手感可后续加系数。
- v0.5 有共享密钥的 HMAC 双向认证和每次连接的随机 challenge；没有传输加密、密钥轮换 UI 或配对流程。默认绑定 0.0.0.0，公网使用仍需自己加防火墙/Tailscale ACL 或后续 TLS。

## 已知边界 / 后续

- 锁屏、UAC/安全桌面、登录界面：未做；任务为 Highest 只扩大普通桌面下的可注入范围。
- 剪贴板：v0.4 支持台式机 ↔ 当前目标的纯文本与静态 PNG；不排队、不离线补发、不做多目标同步；文件、富文本、历史均未做。E5 的敏感 MIME 过滤是尽力而为，Wayland 下无法像 Windows 那样读全系统排除标记；仅提供非 PNG 图片 MIME 的应用不会同步。
- E5 激活时只记日志，不重置鼠标到屏幕中心；第一次切入位置可能在旧位置。
- 多显示器、不同 DPI、鼠标绝对定位、滚轮高分辨率细分、触摸/模拟输入、休眠重连后立即用热键等未专门验证。
- 日志只记连接/断开/切换/错误/协议与能力协商/剪贴板类型、字节数和跳过原因，不记键值或剪贴板正文。

## 构建

在 Windows 上 `powershell -File build.ps1`，产物为项目目录的 `HotKvm.exe`。E5 端无需构建，复制脚本即可。
