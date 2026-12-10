# AGY-PC 工程规范与生产红线 (AGENTS.md)

本文件记录 AGY-PC（WinUI 3 客户端 + 配套 `Server/` 网关）的核心架构约定与生产红线。任何涉及本项目的功能迭代、缺陷修复或网关部署都必须严格遵守。

---

## 1. 生产代码校验红线（严禁再把自己玩死）

- **核心链路强制实测校验**：以下核心模块改动后**必须**完成真实运行校验，严禁只做静态检查或 `py_compile` 就直接切换上线：
  1. **服务端网关（`Server/` 与线上 `~/.local/share/agy-iphone/gateways/`）**：
     - 切换 `current` 软链或重启 `agy-iphone-gateway.service` 前，**必须**先在独立目录用真实参数实例化 `Gateway(...)` 做启动冒烟测试，并运行全量 `python3 -m unittest discover -s Server -p "test_*.py"`。
     - 同步文件到线上网关时，必须先 `diff` 确认不会覆盖线上新增参数（例如 `ApprovalBridge.__init__(..., pre_invocation=...)`）。
     - 永远保留上一版本目录作为即时回滚目标。
  2. **客户端核心与编译（`src/AGY.PC.Core/`、`src/AGY.PC.WinUI/`）**：
     - 核心逻辑（鉴权、会话读写、发送对账、审批/UAC、执行层、SCP/大文件同步）必须通过 `tests/AGY.PC.Tests` 全量校验。
     - 涉及 Windows UI/打包改动，优先通过在线 Windows 设备执行 `scripts/build-winui.ps1 -Runtime win-x64 -SkipUiCheck` 实测编译通过。
- **非核心边缘项追求效率**：非核心项（如 `--ui-check` 截图比对、次要提示文案、局部样式微调）可适当跳过冗余检查，避免拖慢交付效率。

---

## 2. Windows 权限、输入法（UIPI）与 UAC 安全审批

- **主进程严禁 `requireAdministrator`**：
  - `src/AGY.PC.WinUI/app.manifest` 必须保持 `level="asInvoker"`。
  - 原因：高完整性级别（管理员）窗口会触发 Windows **UIPI**，直接拦截**微信语音输入 / 微信输入法等第三方输入法**和普通权限桌面拖拽。
- **按需提权 + Windows 专属 UAC 审批**：
  - Windows 高危/系统级命令（注册表、服务/驱动、磁盘分区、防火墙/Defender、账户权限、计划任务、关机重启、提权绕过、系统级安装、系统目录递归删除）由 `Server/hybrid.py` 与 `WindowsSecurity.cs` 双重识别。
  - **仅针对 Windows 设备**：高危命令必须由模型在 `reason` 参数中给出清晰理由，即便在 Turbo 模式下也强制抛出 `uac_question` 审批卡片；用户批准后，`HybridBuild.RunAsync` 通过 `runas` 拉起按需提权 PowerShell 子进程执行。

---

## 3. UI 层与执行层解耦（严禁单线程卡死）

- 所有 DPAPI 加解密与状态落盘必须通过 `ExecutionEngine` 后台单写通道执行，禁止在 UI 线程同步写盘。
- 混合构建轮询与任务执行使用独立的 `GatewayClient` 实例，禁止与 UI 的 REST/SSE 争抢连接。
- 长时间操作（项目同步、本地构建、文件/SCP 传输、链接打开、停止、审批/提问回答）必须使用 `RunNonBlocking` / `RunApprovalAction`，严禁使用全局 `busy` 锁死输入框、停止按钮或审批卡片。

---

## 4. 网络稳定性、发送对账与直连原则

- **直连优先、零代理依赖**：优先使用服务器直连 HTTPS（`https://agy-direct.yectech.uk`，Cloudflare DNS 灰云直连 + Caddy 自动 TLS + SSE `flush_interval -1`），不依赖 Cloudflare 代理层，也不要求用户开启代理。
- **长连接保活**：`NetworkTransport.cs` 与 `GatewayClient.cs` 保持 HTTP/2 多路复用、`KeepAlivePingPolicy.Always`（20s PING / 10s 超时）与底层 TCP Keep-Alive。
- **防止卡在「消息发送」**：`POST /messages` 断连超时时自动执行只读 `GET /v1/sessions/{id}` 对账（绝不自动重发）；SSE 断开或超时立即回退一次 `GET` 拉取最新快照。
- **无人值守在线**：启动自动连接带退避重试，连接后自动载入最近活跃/运行中的 Session，确保不在电脑旁也能持续接收远程指令。

---

## 5. 文件同步、SCP 大文件与单端存储

- 取消 25 MiB 死限（HTTP 流式上限 2 GiB，快照条目上限 50,000）；`≥ 25 MiB` 大文件支持通过 `ScpTransfer.cs` + `.agy-scp-manifest.json` 走 OpenSSH `scp` 对拷。
- **单端存储（避免两边重复存）**：`connected_device_build` 默认 `artifactDestination="auto"`：
  - Windows 专属产物（`.exe` / `.msi` / `-win-x64.zip` 等）仅保留在 Windows `Downloads\AGY-Builds` 并回报路径与大小，不回传 Linux 服务端。
  - 跨平台产物（文档、移动端包、图片等）上传服务端。
  - 同步到 Windows 的快照自动跳过非目标平台包（`.dmg`/`.ipa`/`.apk`）与大媒体文件（≥25 MiB `.mp4`/`.iso` 等）；纯系统查询传 `syncWorkspace=false`。
- **断线保结果**：Windows 心跳偶发抖动不强杀运行中的命令，结果先落盘至 `ResultOutbox` 并在网络恢复后补传；服务端支持断线后补交结果（`completed_after_disconnect`）。

---

## 6. 编译产物精简与向下兼容

- `src/AGY.PC.WinUI/AGY.PC.WinUI.csproj` 固定 `<SatelliteResourceLanguages>zh-Hans;zh-CN;en-US</SatelliteResourceLanguages>`，Release 关闭 `.pdb`；`scripts/build-winui.ps1` 自动清理多余语言子目录，只保留 `zh-CN`、`en-us`、`Assets`、`Microsoft.UI.Xaml`、`licenses`。
- `scripts/build-winui.ps1` 自动优先挂载 `%LOCALAPPDATA%\AGY-PC\BuildTools\dotnet-10.0.403`。
- `HybridBuild.DetectTools()` 保持与旧网关 `ALLOWED_TOOLS` 兼容，新增能力通过独立布尔字段（如 `elevated`、`scpAvailable`）上报。
