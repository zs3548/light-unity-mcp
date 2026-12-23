#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;

namespace CodexLightMcp.Editor
{
    [InitializeOnLoad]
    public static class CodexLightMcpHost
    {
        private const int Protocol = 2;
        private static readonly string ProjectRoot = Directory.GetParent(Application.dataPath).FullName;
        private static readonly string StateDirectory = Path.Combine(ProjectRoot, "Library", "CodexLightMcp");
        private static readonly string RequestDirectory = Path.Combine(StateDirectory, "Requests");
        private static double _nextPoll;
        private static double _nextHeartbeat;
        private static bool _busy;
        private static StringBuilder _output;

        [Serializable]
        private sealed class Status
        {
            public int protocol = Protocol;
            public bool ready;
            public bool busy;
            public long heartbeat;
            public string project = ProjectRoot;
            public string editor = Application.unityVersion;
        }

        [Serializable]
        private sealed class Request
        {
            public string summary;
            public long deadline;
        }

        [Serializable]
        private sealed class Response
        {
            public bool ok;
            public string output;
            public string error;
        }

        static CodexLightMcpHost()
        {
            Directory.CreateDirectory(RequestDirectory);
            // A domain reload interrupts a claimed request. Never execute it twice.
            foreach (string directory in Directory.GetDirectories(RequestDirectory))
            {
                if (Guid.TryParseExact(Path.GetFileName(directory), "N", out _) &&
                    File.Exists(Path.Combine(directory, "running.json")) &&
                    !File.Exists(Path.Combine(directory, "response.json")))
                    Complete(directory, false, "", "Editor reloaded during the request. Check the editor before retrying.");
            }
            EditorApplication.update += Update;
            EditorApplication.quitting += () => WriteStatus(false);
            WriteStatus();
        }

        private static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        private static void Update()
        {
            double now = EditorApplication.timeSinceStartup;
            if (now >= _nextHeartbeat)
            {
                _nextHeartbeat = now + 1;
                WriteStatus();
            }

            if (_busy || EditorApplication.isCompiling || EditorApplication.isUpdating || now < _nextPoll) return;
            _nextPoll = now + 0.25;
            foreach (string directory in Directory.GetDirectories(RequestDirectory))
            {
                if (!Guid.TryParseExact(Path.GetFileName(directory), "N", out _)) continue;
                if (File.Exists(Path.Combine(directory, "cancel")) && File.Exists(Path.Combine(directory, "response.json")))
                {
                    CleanupCancelled(directory);
                    continue;
                }
                string pending = Path.Combine(directory, "request.json");
                if (!File.Exists(pending)) continue;
                string running = Path.Combine(directory, "running.json");
                try
                {
                    File.Move(pending, running);
                    Request request = JsonUtility.FromJson<Request>(File.ReadAllText(running));
                    if (Expired(directory, request))
                    {
                        Complete(directory, false, "", "Request expired before compilation.");
                        continue;
                    }
                    _busy = true;
                    Compile(directory, request);
                }
                catch (Exception exception)
                {
                    Complete(directory, false, "", exception.ToString());
                }
                break;
            }
        }

        private static bool Expired(string directory, Request request) =>
            request == null || Now >= request.deadline || File.Exists(Path.Combine(directory, "cancel"));

        private static void Compile(string directory, Request request)
        {
            string source = Path.Combine(directory, "Request.cs");
            string assemblyPath = Path.Combine(directory, "CodexLightMcp_" + Path.GetFileName(directory) + ".dll");
            var builder = new AssemblyBuilder(assemblyPath, source)
            {
                flags = AssemblyBuilderFlags.EditorAssembly
            };
            // Include project script assemblies in addition to Unity's default references.
            var references = builder.defaultReferences.Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            // Tuanjie 1.11 can omit modular engine references even with EditorAssembly set.
            string engineDirectory = Path.GetDirectoryName(typeof(UnityEngine.Object).Assembly.Location);
            string editorDirectory = Path.GetDirectoryName(typeof(EditorApplication).Assembly.Location);
            string engineFacade = Path.Combine(engineDirectory, "UnityEngine.dll");
            builder.excludeReferences = builder.defaultReferences.Where(path =>
                Path.GetFileName(path) == "UnityEngine.dll" &&
                !string.Equals(Path.GetFullPath(path), engineFacade, StringComparison.OrdinalIgnoreCase)).ToArray();
            var engineModules = Directory.GetFiles(engineDirectory, "UnityEngine.*.dll")
                .Concat(Directory.GetFiles(editorDirectory, "UnityEditor.*.dll"))
                .Concat(new[] { engineFacade }.Where(File.Exists));
            var loadedAssemblies = AppDomain.CurrentDomain.GetAssemblies()
                .Where(assembly => !assembly.IsDynamic && !string.IsNullOrEmpty(assembly.Location))
                .Select(assembly => Path.GetFullPath(assembly.Location));
            builder.additionalReferences = CompilationPipeline.GetAssemblies(AssembliesType.Editor)
                .Select(assembly => Path.GetFullPath(assembly.outputPath))
                .Where(path => File.Exists(path) && !references.Contains(path))
                .Concat(engineModules)
                .Concat(loadedAssemblies)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            builder.buildFinished += (_, messages) => EditorApplication.delayCall += () =>
            {
                string errors = string.Join("\n", messages.Where(message => message.type == CompilerMessageType.Error)
                    .Select(message => $"{message.file}({message.line},{message.column}): {message.message}"));
                if (!string.IsNullOrEmpty(errors))
                    Complete(directory, false, "", errors);
                else if (Expired(directory, request))
                    Complete(directory, false, "", "Request expired before execution.");
                else
                    Execute(directory, assemblyPath);
            };
            if (!builder.Build())
                Complete(directory, false, "", "Unity could not start compilation.");
        }

        private static void Execute(string directory, string assemblyPath)
        {
            _output = new StringBuilder();
            try
            {
                var assembly = System.Reflection.Assembly.Load(File.ReadAllBytes(assemblyPath));
                var type = assembly.GetType("CodexLightMcp.Editor.TemporaryScript", true);
                type.GetMethod("Run", BindingFlags.Public | BindingFlags.Static).Invoke(null, null);
                Complete(directory, true, _output.ToString(), null);
            }
            catch (Exception exception)
            {
                Complete(directory, false, _output.ToString(), (exception.InnerException ?? exception).ToString());
            }
            finally
            {
                _output = null;
            }
        }

        public static void Report(object value)
        {
            if (_output == null) return;
            if (_output.Length > 0) _output.AppendLine();
            _output.Append(value == null ? "null" : value.ToString());
        }

        private static void Complete(string directory, bool ok, string output, string error)
        {
            try
            {
                AtomicWrite(Path.Combine(directory, "response.json"), JsonUtility.ToJson(new Response
                {
                    ok = ok,
                    output = output,
                    error = error
                }));
            }
            finally
            {
                _busy = false;
            }
        }

        private static void CleanupCancelled(string directory)
        {
            try
            {
                string marker = Path.Combine(directory, "cancel");
                string response = Path.Combine(directory, "response.json");
                foreach (string path in Directory.GetFiles(directory).Where(path => path != marker && path != response))
                    File.Delete(path);
                File.Delete(response);
                File.Delete(marker);
                Directory.Delete(directory);
            }
            catch (IOException)
            {
                // A compiler or client may still hold a file briefly. Retry on a later poll.
            }
        }

        private static void WriteStatus(bool ready = true)
        {
            AtomicWrite(Path.Combine(StateDirectory, "status.json"), JsonUtility.ToJson(new Status
            {
                ready = ready,
                busy = _busy || EditorApplication.isCompiling || EditorApplication.isUpdating,
                heartbeat = Now
            }));
        }

        private static void AtomicWrite(string path, string content)
        {
            string temporary = path + ".tmp";
            try
            {
                File.WriteAllText(temporary, content, new UTF8Encoding(false));
                if (File.Exists(path))
                    File.Replace(temporary, path, null);
                else
                    File.Move(temporary, path);
            }
            catch (IOException exception)
            {
                Debug.LogWarning("[CodexLightMcp] " + exception.Message);
            }
        }
    }
}
#endif
