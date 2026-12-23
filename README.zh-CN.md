# Unity / 团结轻量 MCP

Unity / 团结轻量 MCP 是一个面向已经打开的 Unity 或团结编辑器的本地 [Model Context Protocol](https://modelcontextprotocol.io/) 桥接。它通过标准输入输出暴露两个工具，编辑器侧只有一个小型 C# 宿主脚本。

## 为什么比完整 Unity MCP 更轻

| 方面 | 轻量 MCP | 完整 Unity MCP 工具包 |
| --- | --- | --- |
| 接入内容 | 一个编辑器宿主文件和 Python 标准库服务 | 较大的包、服务运行时、技能文件和多种集成 |
| 项目改动 | 嵌入式 UPM 包，不需要注册表或第三方依赖 | 通常会新增包依赖和服务资源 |
| 工具数量 | 只提供状态查询和临时编辑器脚本执行 | 通常提供几十个预定义资源、场景和对象工具 |
| Agent 灵活性 | AI 为每个任务生成准确的 C# | 客户端需要适应工具包预设的工具模型 |
| 上下文消耗 | 工具描述小，直接执行 C# | 工具目录更大，通常需要更多中间调用 |
| 运行方式 | 要求目标编辑器已经打开 | 部分工具包可以启动或路由编辑器实例 |
| 维护范围 | Unity API 行为由项目脚本直接控制 | 需要维护更多包 API 和版本兼容性 |

这是有意的取舍。该包不提供高层资源 API、远程托管或自动启动编辑器，而是提供一个窄、快、本地的执行通道，让 AI 继续遵循项目已有的编辑器序列化和评审流程。

## 安装

将本目录复制到项目的 `Packages/` 目录。它是嵌入式 UPM 包，不需要修改 `Packages/manifest.json`。Unity 或团结编辑器会自动发现 `package.json`。

MCP 服务位于 `Tools~/server.py`。带波浪号的目录是工具内容，不会被导入到游戏运行时。

## 客户端配置

服务使用标准 MCP stdio 传输。支持本地 stdio MCP 的客户端都可以使用同一条命令，包括 Codex Desktop、Codex CLI、Claude Code、Cursor、Cline、VS Code、Windsurf、Antigravity 和其他 MCP 客户端。

将路径替换为实际项目路径。

### Codex Desktop 和 CLI

```toml
[mcp_servers.tuanjie-editor]
command = "python"
args = ["<project>/Packages/com.lightunity.mcp/Tools~/server.py", "--project", "<project>"]
tool_timeout_sec = 360
```

### Claude Code

```json
{
  "mcpServers": {
    "tuanjie-editor": {
      "command": "python",
      "args": [
        "<project>/Packages/com.lightunity.mcp/Tools~/server.py",
        "--project",
        "<project>"
      ]
    }
  }
}
```

### 其他 MCP 客户端

配置一个本地 `stdio` 服务：

```text
command: python
args: <project>/Packages/com.lightunity.mcp/Tools~/server.py --project <project>
```

在 Unity 或团结编辑器中打开项目，等待脚本编译完成后再调用工具。

## 工具

### `tuanjie_editor_status`

返回项目路径、编辑器版本、心跳和忙碌状态。

### `tuanjie_execute_editor_script`

将提交的 C# 方法体编译为临时编辑器程序集，并在 Unity 主线程执行。默认引入 `UnityEditor`、`UnityEngine`、LINQ、IO 和常用集合命名空间。使用 `CodexLightMcpHost.Report(value)` 返回简短结果。

```csharp
var scene = UnityEditor.SceneManagement.EditorSceneManager.GetActiveScene();
CodexLightMcpHost.Report(scene.path);
```

编译错误和运行时异常会作为工具错误返回。默认超时为 60 秒，最大为 300 秒。

## 设计和限制

- 目标编辑器必须已经打开，服务不会启动 Unity 或团结编辑器。
- 服务只在本机运行，不监听网络端口，也不需要账号或云中继。
- 临时源码和程序集位于 `Library/CodexLightMcp/Requests/`，完成后会清理。
- 请求由编辑器串行处理。
- 脚本可以修改它在 C# 中能够访问的编辑器状态。操作 Prefab、场景、材质等原生资源时，必须遵循项目的 Unity 序列化资源规则。
- 超时的脚本可能已经开始执行。重试修改操作前先检查编辑器状态。

## 许可证

MIT。该包不包含 Unity 或团结引擎，它们仍分别适用自己的许可条款。
