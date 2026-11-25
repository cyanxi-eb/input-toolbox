# 命令工作台与本机程序接口

运行 `KeyboardTyper.exe` 后，从顶部在宏工作台和命令工作台之间切换。

## 保存和使用命令片段

填写名称、执行方式和命令正文，再点击「保存」。左侧可以按名称或执行方式搜索。命令库使用 Windows 当前用户的 DPAPI 保存到 `%LOCALAPPDATA%\KeyboardTyper\commands.v1`。

- **预览**可以为 `{{变量}}` 填值并查看渲染结果。值按字面替换，因此可以在提交之前检查语法和目标。
- **填入窗口**会打开预览。确认后应用把单行文字发送到上一个目标窗口。检查输入后可以手动回车。多行内容可以从预览复制。
- **直接执行**使用所选客户端启动已填写的固定命令或脚本。输出区实时显示标准输出、错误输出和运行状态，结束后显示退出码。勾选「JSON 换行」可以格式化完整的 JSON 输出。含参数占位符的片段用于预览和填入。

直接运行的超时为 1 到 600 秒。可用「取消执行」提前结束运行。对本机进程会关闭客户端进程组，对服务器方案会向 SSH 会话发送停止请求。已经启动的远端任务能否停止取决于服务器和命令。输出保存在本次运行会话中。标准输出和错误输出各保留前 65536 个字符，超出时会标记截断。

## 执行方式

客户端需要能从桌面程序继承的 Windows PATH 中找到。CMD 和 WSL 使用系统目录中的可执行文件。Windows 本地进程的工作目录为当前用户目录。

| 执行方式 | 目标及运行条件 |
| --- | --- |
| 仅填入 | 适用于任意能接收模拟键盘输入的前台窗口。 |
| CMD | 使用系统 `cmd.exe`。命令用于批处理，由 CMD 解释。 |
| PowerShell 7 | 需要 `pwsh.exe`。脚本按机器配置的 PowerShell 执行策略运行，无需加载用户配置文件。 |
| WSL | 需要安装 WSL 和带 Bash 的发行版。目标填写发行版名称，留空使用默认发行版。 |
| SSH | 可选用保存的服务器方案，或使用 `ssh.exe` 和已配置好的非交互登录。使用 `ssh.exe` 时目标填写 SSH 主机别名或 `user@host`，远端需要 Bash。 |
| SQLite | 需要 `sqlite3.exe`。目标填写已有的本地数据库文件绝对路径。 |
| PostgreSQL | 需要 `psql.exe`。目标填写数据库名或连接配置，认证使用已有的 PostgreSQL 客户端配置。 |
| SQL Server | 需要 `sqlcmd.exe`。目标填写实例，使用 Windows 集成认证。脚本可用 `USE` 选择数据库。 |

## SSH 服务器方案

在命令工作台点击「管理服务器」，填写显示名称、地址、端口、用户名和密码。保存后从工作台上方选择该方案，可以保存和执行该服务器专属的命令。方案和密码使用当前 Windows 用户的 DPAPI 加密，保存在 `%LOCALAPPDATA%\KeyboardTyper\servers.v1`。

## CLI

在命令工作台勾选「启用本机 CLI / MCP」，并在相关的命令或宏上允许本机程序调用并保存。接口只在当前 Windows 用户和桌面会话内可用，状态随桌面程序关闭而清空。屏幕操作型宏需要先在桌面端「绑定上一个窗口」。调用时绑定的窗口要处于前台。使用不需要初始目标的宏时，例如纯等待或宏自行打开应用，可以直接发起。

```powershell
& .\InputToolbox.Cli.exe list
& .\InputToolbox.Cli.exe validate macro .\example-macro.json
& .\InputToolbox.Cli.exe preview '<command-id>' 'number=42'
& .\InputToolbox.Cli.exe run command '<command-id>' --wait
& .\InputToolbox.Cli.exe run macro '<macro-id>'
& .\InputToolbox.Cli.exe status '<run-id>'
& .\InputToolbox.Cli.exe cancel '<run-id>'
```

命令输出 JSON。成功响应带 `ok` 和 `data`。错误响应带 `ok: false` 及 `error.code`、`error.message`。调用 `run` 返回 `runId`。加 `--wait` 会等待最终状态。状态为 `running`、`cancelling`、`succeeded`、`failed`、`cancelled` 或 `timed_out`。命令的最终结果另带 `exitCode`、`stdout`、`stderr` 和 `truncated`。接口目录列出名称、ID 和参数名。命令正文由显式允许的预览返回。

## MCP

在 MCP 客户端添加一个 stdio 服务。命令填写解压目录中的 `InputToolbox.Cli.exe` 绝对路径，参数填写 `mcp`。桌面程序开启本机接口后，客户端可以发现以下工具。

| 工具 | 用途 |
| --- | --- |
| `toolbox_list` | 列出已保存的命令和宏，含 ID 与本机调用权限。 |
| `toolbox_validate` | 校验给定的宏或方案 JSON。 |
| `toolbox_preview` | 使用已允许的命令 ID 和具名参数预览片段。 |
| `toolbox_run` | 运行一条已允许的固定命令或已保存的宏，返回 `runId`。 |
| `toolbox_status` | 查询运行状态和可用结果。 |
| `toolbox_cancel` | 请求取消运行。 |

MCP 使用 `2025-11-25` 版本的 stdio JSON-RPC 工具接口。[MCP stdio 规范](https://modelcontextprotocol.io/specification/2025-11-25/basic/transports)

## 构建与端到端检查

```powershell
dotnet build -c Release .\Cli\InputToolbox.Cli.csproj -o dist\control
dotnet build -c Release .\Tests\KeyboardTyper.Checks.csproj -o dist\checks
& .\dist\checks\KeyboardTyper.Checks.exe --control .\dist\control\InputToolbox.Cli.exe
```

执行端检查使用本机 CMD。PATH 中存在 PowerShell 7 或 SQLite 时，还会运行对应的真实客户端测试。控制检查使用隔离的本地命令库和宏库，涵盖 CLI 调用、MCP 握手、状态和取消。
