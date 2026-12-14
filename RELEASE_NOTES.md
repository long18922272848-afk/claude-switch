# Release notes

## v1.3.0 · 检查站稳定自动解锁与技能链接兼容 / Checkpoint Auto-Unlock & Skill Links

### 中文

- **检查站稳定自动解锁（方案 A）**：
  - 检查站页面与「配置节点与规则」弹窗新增「自动解锁」独立开关（默认开启，旧版配置文件自动兼容 `AutoUnlockEnabled = true`、`AutoUnlockStableCount = 3`、`AutoUnlockProbeIntervalSeconds = 5`）。
  - 自动触发锁死后，检查站绝不私自修改你的代理选择组；仅在 Clash 核心可达、端口与 `rule` 模式合规、**已切回固定锁定节点**且无未拦截违规连接时，每 5 秒探测一次出口 IP，连续 3 次实测出口 IP 严格一致即自动解除 `hosts` 黑洞与门控 `REJECT` 恢复放行，并自动关闭红灯告警弹窗、推送托盘恢复通知。
  - 手动暂停锁死（`MANUAL_LOCK`）与外部手动切换 `REJECT`（`EXTERNAL_REJECT`）永不自动解锁；单组 `REJECT` 模式下不会擅自切回代理组，需手动核验解锁（配置双组门控即可无人值守自动解锁）。
  - 锁死卡片、托盘菜单与置顶告警弹窗实时展示稳定核验进度（弹窗去重排并稳定高度，宽/中/窄屏 96/144 DPI 防重叠）。
- **并发与安全边界加固**：
  - 引入外部控制平面互斥锁 `mutationGate` 与状态代次校验，串行化所有门控/断连/`hosts` 写操作；自动解锁与手动解锁提交前均重读最新 Clash 快照与端口归属，消除探测窗口内的 TOCTOU 风险；`hosts` 解锁失败直接中止，门控恢复失败自动回滚 `hosts` 黑洞。
  - 命令行 `--network-guard-status` 升级为严格只读审计（`InspectStatus`），绝不覆写常驻面板状态文件或触发意外锁死/解锁。
- **技能目录链接安全跳过**：
  - 本地记忆与 Skills 同步时，自动识别并跳过 `skills/` 顶层的符号链接/目录联接（不读取外部目标文件），并在摘要、索引、弹窗与 `--knowledge` 输出中明确列出跳过项；嵌套技能目录链接与记忆链接仍严格阻断发布，设置解析异常不再泄露敏感配置内容。

### English

- **Option A Automatic Checkpoint Unlock**:
  - Added an independent **自动解锁 (Auto-Unlock)** toggle in the Checkpoint header and settings dialog (enabled by default; legacy configs safely default to 3 consecutive matching probes at 5-second intervals).
  - Never mutates your proxy selector group automatically. After an automatic lockdown, once Clash is reachable, compliant, and **back on your locked node**, the guard probes the exit IP every 5 seconds and unlocks after 3 consecutive verified matches—clearing the hosts blackhole, restoring the gate group, closing the alert dialog, and showing a tray notification.
  - Manual locks (`MANUAL_LOCK`), external `REJECT` locks (`EXTERNAL_REJECT`), and single-group `REJECT` locks never auto-unlock.
- **Concurrency, TOCTOU & Read-Only CLI Hardening**:
  - Serialized all external Clash/hosts mutations under `mutationGate` with versioned state commits, fresh Clash snapshot/port re-checks right before unlock, fail-closed hosts-unlock checks, and automatic hosts-blackhole rollback if gate restoration fails.
  - `--network-guard-status` now runs a strictly read-only inspection (`InspectStatus`) without mutating state files, Clash groups, or hosts.
- **Safe Exclusion of External Skill Directory Links**:
  - Live knowledge sync safely skips top-level directory junctions/symlinks under `skills/` without reading their targets and discloses excluded paths in the index, UI dialog, hook context, and `--knowledge` output, while nested skill links and linked memory folders continue to block publication.

## v1.2.0 · 检查站、缓存额度与安全加固 / Network Checkpoint, Cached Usage & Hardening

### 中文

- **通用网络检查站（Network Guard）**：
  - 左栏新增「检查站」页面与托盘快捷入口，附带像素小克警官巡逻、哨兵守闸拉闸与主工位警报红灯动效。
  - 完全去除个人节点硬编码，适配任意 Clash Verge Rev 管道与本地 Mihomo / Clash HTTP 控制接口（`127.0.0.1` / `localhost`）；同时支持单组模式与双组门控模式。
  - 新增「配置节点与规则」弹窗与「标定当前节点」一键绑定，自动拉取本机 Clash 全部选择组与节点，并支持探测出口 IP、自定义端口/进程/禁止项及节点与 IP 严格锁开关。首次运行默认处于只读待配置状态，不误报、不弹窗。
  - 开启自动熔断后，检测到 Clash 离线、端口归属变化、模式非 `rule`、节点漂移/误入直连或自动选择、存在违规 Claude/Anthropic 活跃连接、出口 IP 变化或连续波动超时时，立即切至 `REJECT`（若支持）并切断活跃连接，锁死状态持久化并在核验全部通过后才解锁。
  - 新增 `CoworkVMService`、MSIX `ClaudeStartup` 与启动项巡检（自动忽略 `claude-switch` 自身），支持按需一键禁用。
- **缓存额度与多语言界面支持**：
  - 支持只读解析独立账号目录 `Cache\Cache_Data` 中的 `/api/oauth/profile` 与 `/api/organizations/<org>/usage` 缓存响应（支持 gzip、Brotli 及 Windows 自带 Zstd），账号窗口关闭时仍可读取带原时间戳的额度与邮箱。
  - 扩展桌面端额度控件识别，覆盖繁体中文、英文与简体中文、多窗口合并、拆分重置说明及首次消息前状态，保留独立观测时间并防止过期误判。
- **Token 统计 18 种趣味参照**：
  - 升级为 18 种趣味参照洗牌轮换（《小王子》、《静夜思》、《千字文》、稿纸、4K 星空图等），按所选时段总 Token（含缓存）换算，悬停可查假设与精确算式。
- **登录回调、命令行与接力安全加固**：
  - 严格校验官方登录回调路由与面板进程令牌，投递前弹出确认，阻止非登录链接或过期票据打开关闭的账号。
  - 命令行 `--open` / `--switch` 增加交互终端确认；重启账号严格核验原 PID 与进程启动时间；日志不再记录明文邮箱。
  - 空闲任务接力不再强行激活原窗口，并改用现有窗口导航避免误重建已关闭实例。

### English

- **Universal Network Checkpoint (Network Guard)**:
  - New **检查站** tab and tray controls with animated pixel patrol officers, sentry barrier lever, and workstation alarm states.
  - Adapts to any user's Clash Verge Rev named pipe or loopback Mihomo/Clash HTTP controller (`127.0.0.1` / `localhost`), supporting both single-group and optional two-stage gate setups with zero hardcoded personal nodes or IPs.
  - Starts safely in passive unconfigured mode; bind your own proxy group, node, and exit IP via **配置节点与规则** or **标定当前节点** before enabling automatic lockdown on proxy outage, mode/node/IP drift, rule violations, or consecutive probe failures.
  - Includes read-only startup inspection for `CoworkVMService`, MSIX `ClaudeStartup`, and autostart entries (excluding `claude-switch` itself) with optional one-click disable.
- **Cached Quota & Multilingual Desktop Usage**:
  - Read-only Chromium blockfile cache lookup for `/api/oauth/profile` and `/api/organizations/<org>/usage` (gzip, Brotli, and Windows inbox Zstd), plus Traditional Chinese / English / Simplified Chinese UIA quota controls and dated reset expiration.
- **18 Rotating Token Comparisons**:
  - Shuffled deck of 18 intuitive comparisons over total tokens (including cache) with hover formulas.
- **Login Callback, CLI & Relay Hardening**:
  - Strict login route allowlist, process-bound tickets with confirmation before delivery, interactive confirmation for `--open`/`--switch`, email redaction in logs, and non-disruptive idle relay handling.

## v1.1.0 · 小克的办公室 / Little Ke’s Office

作者的 Claude 账号被封禁了，于是给小克留了一张旧办公桌。

在「小克的日常 → 办公室」里，新增账号会点亮一个工位。移除账号后，它的桌子会搬到落灰的角落。点任意一张桌子，都能查看昵称、使用起止日期和累计天数。记录保存在本机。

After the author's Claude account was banned, we wanted Little Ke to have a place to keep an old desk.

Open **小克的日常 → 办公室** (Little Ke’s Daily Life → Office). Adding an account lights up a new desk. Removing it moves the desk to a dusty corner. Select any desk to see the account nickname, its date range and total days. Desk history stays on your computer.

## v1.0.0

首次公开的 Windows x64 发行版。项目名与可执行文件分别为 `claude-switch` 和 `claude-switch.exe`。

### 功能

- 官方 Claude 桌面端的独立账号目录、登录回调与账号切换。
- 本地 Code 会话索引同步，以及可选的任务快照与续接流程。
- 当前／历史额度显示、本机 Token 合并统计、按日热图与作品倍数对照。
- 圆角热图格子与深色日期浮层，支持中文万／亿单位和键盘日期导航。
- 本地记忆与 Skills 资料入口，可单独启用 Code hooks。
- 像素角色、浅色／深色主题、邮箱显示开关与托盘入口。

### 发布内容

Windows ZIP 按固定文件清单生成，包含程序和公开说明，不包含开发者账号、聊天记录、登录凭据、日志、个人用量、历史构建备份或真实截图。源码测试使用合成数据。MIT 许可见 [LICENSE](LICENSE)。

### 使用范围

目标环境为 Windows 10 / 11 x64 和 .NET Framework 4.8，需要官方 Claude 桌面端。构建与隔离验证不代表已覆盖每个 Windows / Claude 版本组合。

自动接力默认开启；仅想切换账号时，可在面板关闭该选项。Token 统计只覆盖本机可读取记录，并不是完整的云端账单。运行后会在使用者电脑生成本地账号与工作流数据，详见 [PRIVACY.md](PRIVACY.md)。

程序未进行代码签名。下载时可使用随发布提供的 SHA-256 校验值核对 ZIP。
