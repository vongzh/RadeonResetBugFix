# RadeonResetBugFix

在 Proxmox VE 上直通 Radeon 780M 时，Windows 首次启动可以正常输出，下一次开机却可能出现代码 43。这个 Windows 服务在关机前禁用核显，开机后再启用，整个过程保留 QEMU 虚拟显卡，让你可以继续使用 noVNC。

[下载 Windows x64 版](https://github.com/vongzh/RadeonResetBugFix/releases/latest/download/RadeonResetBugFixService.exe) · [SHA-256 校验文件](https://github.com/vongzh/RadeonResetBugFix/releases/latest/download/SHA256SUMS.txt) · [发布记录](https://github.com/vongzh/RadeonResetBugFix/releases)

## 适用环境

| 项目 | 要求 |
| --- | --- |
| 来宾系统 | Windows 11 x64，管理员权限 |
| 直通核显 | 一块 AMD Radeon 780M，PCI ID `1002:1900` |
| 虚拟显卡 | QEMU 标准 VGA，PCI ID `1234:1111`，保持启用 |
| 运行时 | 发布版已包含 .NET 10，无需单独安装 |

在 Ryzen 7 8845HS 上，v1.0.1 已通过 Windows 内部重启和完整关机后再开机两项测试。两次均恢复了 1920×1080 核显输出和 1280×800 虚拟显示。其他硬件组合未经验证。

**安装前先确认两块显卡正常。** 如果 780M 已报代码 43，请先恢复设备。服务不会自动重试代码 43，也不会修改宿主机的 VFIO 配置。不要与其他显卡启停服务同时使用。

## 安装

1. 备份虚拟机，确认能通过 noVNC 管理 Windows。下载 EXE 与校验文件，在下载目录运行 `Get-FileHash .\RadeonResetBugFixService.exe -Algorithm SHA256`，与校验文件比较。发布文件未签名。
2. 将 EXE 放入 `C:\Program Files\RadeonResetBugFixService`。服务以 LocalSystem 身份运行，安装目录只应允许管理员和系统写入。
3. 在管理员 PowerShell 中运行以下只读检查。确认测试通过，两个设备都显示 `Problem = 0` 和 `Started = True`。

```powershell
Set-Location 'C:\Program Files\RadeonResetBugFixService'
.\RadeonResetBugFixService.exe self-test
.\RadeonResetBugFixService.exe diagnose
```

继续在同一窗口注册服务。已有同名服务时请勿重复注册。

```powershell
$ErrorActionPreference = 'Stop'
$name = 'RadeonResetBugFixService'
$exe = (Resolve-Path ".\$name.exe").Path
New-Service -Name $name -BinaryPathName ('"' + $exe + '" service') -StartupType Automatic
& $exe configure-timeout
if ($LASTEXITCODE -ne 0) { throw '设置预关机超时失败，请检查权限' }
Start-Service $name
Get-Service $name
```

## 验证与排错

保存工作后，从 Windows 内正常重启。也可以执行 `shutdown.exe /s /t 0`，等 PVE 显示虚拟机完全停止后再开机。确认物理屏幕和 noVNC 都有画面，查看安装目录下的 `RadeonResetBugFixService.log`。

| 阶段 | 日志与行为 |
| --- | --- |
| 预关机 | 收到 `Pre-shutdown` 后，仅当两块显卡正常且目标唯一时禁用核显。预期代码 22，禁用命令最多等待 15 秒。 |
| 开机 | 等待设备枚举，识别到代码 22 后启用核显。预期代码 0，启用命令最多等待 30 秒。 |
| 普通停止服务 | 不禁用显卡。 |

服务独立的预关机时限为 60 秒。启动时也会启用被用户手动禁用的目标核显。快速启动、休眠、更新重启和强制断电可能绕过预关机流程。日志包含设备实例 ID，公开前请检查。

## 卸载

在管理员 PowerShell 中运行以下命令。若核显仍为代码 22，可通过 noVNC 在设备管理器中手动启用。

```powershell
Stop-Service RadeonResetBugFixService -ErrorAction Stop
sc.exe delete RadeonResetBugFixService
```

## 构建与发布

使用 .NET 10 SDK。在仓库根目录执行以下命令。

```powershell
dotnet run --project src -c Release -- self-test
dotnet publish src -c Release -r win-x64 --self-contained true -o dist
```

`dev` 和 `main` 分支推送时运行 CI。推送 `vX.Y.Z` 标签后，GitHub Actions 构建 Windows x64 单文件版，执行逻辑测试并发布 EXE 和 SHA-256 校验文件。CI 不包含真实的 GPU 直通测试。

## 来源与许可

本项目参考了 [inga-lovinde/RadeonResetBugFix](https://github.com/inga-lovinde/RadeonResetBugFix) 的预关机处理思路，采用独立的 .NET 10 实现，保留虚拟显卡并针对指定 PCI 设备检查状态。使用 [Apache License 2.0](LICENSE)。
