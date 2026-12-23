# Light Unity MCP and Tuanjie

Light Unity MCP is a small local [Model Context Protocol](https://modelcontextprotocol.io/) bridge for an already-open Unity or Tuanjie Editor. It exposes two tools through standard input/output and keeps the editor integration in one small C# file.

## Why use it instead of a full Unity MCP package?

| Area | Light Unity MCP | Full Unity MCP packages |
| --- | --- | --- |
| Integration | One editor host file plus a standard-library Python server | A larger package, server runtime, generated skills and multiple integrations |
| Project changes | Embedded UPM package, no registry or third-party dependency | Usually adds a package dependency and server assets |
| Tool surface | Two focused tools, status and temporary editor script execution | Dozens of predefined asset, scene, GameObject and project tools |
| Agent flexibility | Every MCP client can generate the C# for the exact task | The client must learn the package's predefined tool model |
| Token use | Small tool schema and direct C# | Larger tool catalog and more intermediate calls |
| Runtime | Requires the target editor to already be open | Some packages can start or route editor instances |
| Maintenance | Unity API behavior stays in the generated script and project | More package APIs and version compatibility surface |

The trade-off is intentional. This package does not provide a high-level resource API, remote hosting or editor auto-start. It gives an AI agent a narrow, local execution channel while the project keeps its existing editor serialization rules and review workflow.

## Installation

Copy this package directory into the project's `Packages/` directory. The package is embedded and does not require a change to `Packages/manifest.json`. Unity or Tuanjie discovers the `package.json` automatically.

The MCP server is at `Tools~/server.py`. The tilde folder is package content for tools and is not imported into the Unity player.

## Client configuration

The server uses standard MCP stdio transport. Any client that supports local stdio MCP servers can use the same command, including Codex Desktop, Codex CLI, Claude Code, Cursor, Cline, VS Code, Windsurf, Antigravity and other MCP clients.

Replace the paths with your project location.

### Codex Desktop and CLI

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

### Generic MCP clients

Configure a local `stdio` server with:

```text
command: python
args: <project>/Packages/com.lightunity.mcp/Tools~/server.py --project <project>
```

Open the project in Unity or Tuanjie and wait for script compilation before calling the tools.

## Tools

### `tuanjie_editor_status`

Returns the project path, editor version, heartbeat and busy state.

### `tuanjie_execute_editor_script`

Compiles the submitted C# method body into a temporary editor assembly and executes it on the Unity main thread. `UnityEditor`, `UnityEngine`, LINQ, IO and common collection namespaces are in scope. Use `CodexLightMcpHost.Report(value)` for concise output.

```csharp
var scene = UnityEditor.SceneManagement.EditorSceneManager.GetActiveScene();
CodexLightMcpHost.Report(scene.path);
```

Compilation errors and runtime exceptions are returned as tool errors. The default timeout is 60 seconds and the maximum is 300 seconds.

## Design and limits

- The target editor must already be open. The server does not launch Unity or Tuanjie.
- The server is local and uses no network listener, account or cloud relay.
- Temporary source and assemblies are stored under `Library/CodexLightMcp/Requests/` and are cleaned after completion.
- Requests are processed serially by the editor.
- The script can mutate any editor state available to its C# code. Use the project's Unity serialization rules for Prefabs, Scenes, materials and other native resources.
- A timed-out script may have started execution. Check the editor before retrying a mutation.

## License

MIT. The package does not include Unity or Tuanjie, and their respective licenses still apply.
