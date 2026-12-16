# Quickstart（个人版，一条可信私网内）

HotKvm 的参考用法是 **一台 Windows 源机 + 一台笔记本（Windows 或 Linux）先跑通**。先把机器放进同一个 Tailscale / WireGuard 私网，或同一隔离局域网；不要把 24810 直接映射到公网。完整机制和已知边界见 [README](../README.md)；本页只讲最短路径。

## 1. 构建

在 Windows 机器上（系统自带 .NET Framework 4.8，无需安装依赖）：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

产物是项目根目录的 `HotKvm.exe`。Linux 接收端直接用 `client-linux.py`。

## 2. Windows 源机（server）

在**以管理员身份打开的 PowerShell**里，把示例地址换成你实际的私网地址：

```powershell
.\scripts\install-windows.ps1 -Role server -Port 24810
```

它会安装到 `%LOCALAPPDATA%\Programs\HotKvm\HotKvm.exe`，建登录自启任务 `HotKvmServer` 并立即启动——这就是参考部署里的方式。建议只对私网网段放开 TCP 24810；也可以直接绑定私网 IP（例：`-BindAddress 100.64.0.1`）。

## 3. 笔记本或 Linux 接收端

Windows 笔记本：

```powershell
.\scripts\install-windows.ps1 -Role client -ClientName laptop -ServerHost 100.64.0.1 -Port 24810
```

Linux 接收端（需要能写 `/dev/uinput`，通常在 `input` 组；剪贴板需要 Wayland 的 `wl-copy` / `wl-paste`）：

```sh
./scripts/install-linux.sh 100.64.0.1 24810 e5
```

它安装到 `~/.local/share/hotkvm/hotkvm_client.py`，并启用 systemd 用户服务 `hotkvm-client.service`。第三台设备使用另一个槽位名（Windows client 可用 `-ClientName e5`；Linux 脚本第三个参数用 `laptop`）。当前参考实现只有 `laptop` / `e5` 两个远程槽位。

手动运行/卸载命令和 Windows 日志位置见 README；Linux 查状态：`systemctl --user status hotkvm-client`。

## 4. 用

- 在台式机的键盘上按：`Ctrl+Alt+1` 台式机，`Ctrl+Alt+2` 笔记本槽位，`Ctrl+Alt+3` 第二个槽位。
- 台式机托盘图标右键：切目标、看三端在线、开启剪贴板。
- 剪贴板默认关；右键勾选「同步剪贴板（文本 + PNG，仅当前目标）」后，复制文本或截图，再切目标粘贴。首次勾选后写进 `%LOCALAPPDATA%\HotKvm\settings.ini`，以后重启保留选择；目标本身每次重启仍回台式机。

## 5. 卸载

```powershell
.\scripts\install-windows.ps1 -Role server -Uninstall   # 或 -Role client
```

```sh
./scripts/install-linux.sh --uninstall
```

脚本只移除自启任务/服务和安装的程序/脚本，不删个人设置或备份。要彻底清理，再自行删除 `%LOCALAPPDATA%\HotKvm` 与 `~/.local/share/hotkvm`。
