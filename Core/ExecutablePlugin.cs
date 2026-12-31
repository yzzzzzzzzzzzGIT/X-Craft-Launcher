using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace XCraft.Core
{
    internal sealed class ExecutablePlugin
    {
        internal string Id { get; private set; }
        internal string Name { get; private set; }
        internal string Entry { get; private set; }
        internal bool IsDll => Entry.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
        private string Version { get; set; }
        private string Author { get; set; }
        private string Description { get; set; }
        private bool IsLegacy { get; set; }
        private bool IsLooseDll { get; set; }
        internal string[] Requested { get; private set; }
        internal string[] SupportedPermissions => Requested.Where(Supported.Contains).ToArray();
        private string PackagePath { get; set; }
        private byte[] Digest { get; set; }
        private const int MaxFrame = 1024 * 1024;
        private const long MaxPackage = 128L * 1024 * 1024;
        private static readonly HashSet<string> Supported =
            new HashSet<string>(new[] { "instances.read", "worlds.read", "settings.read", "environment.read" }, StringComparer.OrdinalIgnoreCase);

        internal static ExecutablePlugin Inspect(string path)
        {
            using (var stream = File.OpenRead(path))
            using (var hash = SHA256.Create())
            {
                if (stream.Length > MaxPackage) throw new InvalidDataException("插件包超过 128 MiB。");
                byte[] digest = hash.ComputeHash(stream);
                stream.Position = 0;
                if (string.Equals(Path.GetExtension(path), ".dll", StringComparison.OrdinalIgnoreCase))
                {
                    string sidecar = Path.Combine(Path.GetDirectoryName(path), "plugin.json");
                    var info = new FileInfo(sidecar);
                    var metadata = info.Exists && info.Length <= 32768 ? Json.ParseFile(sidecar) : null;
                    string dll = Path.GetFileName(path);
                    var result = FromManifest(metadata, path, digest, dll);
                    result.IsLooseDll = true;
                    return result;
                }
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    var metadata = archive.GetEntry("plugin.json");
                    if (metadata == null || metadata.Length > 32768)
                        throw new InvalidDataException("插件包根目录缺少可读取的 plugin.json。");
                    using (var reader = new StreamReader(metadata.Open(), Encoding.UTF8))
                    {
                        var manifest = Json.ParseText(reader.ReadToEnd());
                        string entry = Json.GetStr(manifest, "entry");
                        if (entry == null || archive.GetEntry(entry) == null)
                            throw new InvalidDataException("插件包缺少清单指定的入口文件。");
                        return FromManifest(manifest, path, digest, entry);
                    }
                }
            }
        }

        private static ExecutablePlugin FromManifest(Dictionary<string, object> manifest, string path, byte[] digest, string entry)
        {
            string id = manifest == null ? "legacy." + Guid.NewGuid().ToString("N") : Json.GetStr(manifest, "id");
            string statedEntry = Json.GetStr(manifest, "entry");
            string version = Json.GetStr(manifest, "version") ?? "0.0.0";
            if (!Regex.IsMatch(id ?? "", @"\A[a-zA-Z0-9][a-zA-Z0-9._-]{2,63}\z") ||
                string.IsNullOrWhiteSpace(entry) || entry != Path.GetFileName(entry) || entry.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                (statedEntry != null && !string.Equals(entry, statedEntry, StringComparison.OrdinalIgnoreCase)) ||
                (!entry.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !entry.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("插件清单需要声明包根目录的 DLL 或 EXE 入口。");
            string name = Json.GetStr(manifest, "name") ?? Path.GetFileNameWithoutExtension(entry);
            return new ExecutablePlugin
            {
                Id = id, Name = name, Entry = entry, PackagePath = path, Digest = digest, Version = version,
                Author = Json.GetStr(manifest, "author") ?? "", Description = Json.GetStr(manifest, "description") ?? "",
                IsLegacy = manifest == null,
                Requested = (Json.GetArr(manifest, "permissions") ?? Array.Empty<object>()).OfType<string>()
                    .Where(permission => permission.Length <= 100).Distinct(StringComparer.OrdinalIgnoreCase).Take(100).ToArray()
            };
        }

        internal Task RunAsync(Func<string, object> invoke, IProgress<string> progress, CancellationToken token) =>
            RunInternalAsync(null, invoke, progress, token);

        internal Task RunReferenceAsync(string reference, Func<string, object> invoke, IProgress<string> progress, CancellationToken token) =>
            RunInternalAsync(reference, invoke, progress, token);

        internal static bool IsReferenceHost(string path)
        {
            if (!File.Exists(path) || !string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase)) return false;
            var info = FileVersionInfo.GetVersionInfo(path);
            return info.ProductName == "XCL2" && info.OriginalFilename == "XCL2.dll" && info.FileMajorPart == 2;
        }

        private async Task RunInternalAsync(string reference, Func<string, object> invoke, IProgress<string> progress, CancellationToken token)
        {
            if (IsDll && !IsReferenceHost(reference))
                throw new InvalidOperationException("运行 DLL 需要选择本机的参考版启动器 EXE。");
            string folder = Path.Combine(Config.DataDirectory, "PluginSessions", Guid.NewGuid().ToString("N"));
            string binary = Path.Combine(folder, "package");
            string data = Path.Combine(folder, "data");
            try
            {
                Directory.CreateDirectory(binary);
                Directory.CreateDirectory(data);
                using (var source = File.OpenRead(PackagePath))
                using (var hash = SHA256.Create())
                {
                    if (source.Length > MaxPackage || !Digest.SequenceEqual(hash.ComputeHash(source)))
                        throw new IOException("插件包在授权后已发生变化，请重新选择。");
                    source.Position = 0;
                    if (IsLooseDll)
                    {
                        using (var output = File.Open(Path.Combine(binary, Entry), FileMode.CreateNew)) source.CopyTo(output);
                    }
                    else
                        using (var archive = new ZipArchive(source, ZipArchiveMode.Read)) Extract(archive, binary);
                }

                string launcher = Path.Combine(binary, Entry);
                string runtime = null;
                if (IsDll)
                {
                    runtime = Path.Combine(folder, "runtime");
                    Directory.CreateDirectory(runtime);
                    launcher = Path.Combine(runtime, "XCL2.exe");
                    File.Copy(reference, launcher);
                    if (!IsReferenceHost(launcher)) throw new InvalidDataException("参考版宿主文件不匹配。");
                }

                using (var sandbox = new PluginAppContainer())
                {
                    GrantDirectory(folder, sandbox.Identity, FileSystemRights.ReadAndExecute, InheritanceFlags.None);
                    GrantDirectory(binary, sandbox.Identity, FileSystemRights.ReadAndExecute, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit);
                    if (IsDll)
                        GrantDirectory(runtime, sandbox.Identity, FileSystemRights.ReadAndExecute, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit);
                    GrantDirectory(data, sandbox.Identity, FileSystemRights.Modify, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit);
                    PluginAppContainer.SetDataIntegrity(data);
                    string pipeName = (IsDll ? @"LOCAL\" : "") + "XCraft.plugin." + Guid.NewGuid().ToString("N");
                    var bytes = new byte[32];
                    using (var random = RandomNumberGenerator.Create()) random.GetBytes(bytes);
                    string sessionToken = BitConverter.ToString(bytes).Replace("-", "");
                    var environment = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["SystemRoot"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                        ["windir"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                        ["LOCALAPPDATA"] = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        ["TEMP"] = data, ["TMP"] = data, ["XCL2_PLUGIN_DATA_DIR"] = data,
                        ["XCL2_PLUGIN_PIPE"] = pipeName, ["XCL2_PLUGIN_SESSION_TOKEN"] = sessionToken,
                        ["XCL2_PLUGIN_PROTOCOL_VERSION"] = "1"
                    };
                    if (IsDll)
                    {
                        string programFiles = Environment.GetEnvironmentVariable("ProgramW6432") ??
                            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                        environment["DOTNET_ROOT"] = Path.Combine(programFiles, "dotnet");
                        environment["DOTNET_ROOT_X64"] = environment["DOTNET_ROOT"];
                        environment["DOTNET_BUNDLE_EXTRACT_BASE_DIR"] = data;
                        environment["XCL2_PLUGIN_PARENT_PID"] = CurrentPid();
                        environment["XCL2_PLUGIN_EXECUTION_MODE"] = "Sandbox";
                        environment["XCL2_PLUGIN_ENTRY"] = Path.Combine(binary, Entry);
                        environment["XCL2_PLUGIN_METADATA"] = Json.Ser.Serialize(new
                        {
                            declaredId = Id, instanceId = Id, name = Name, version = Version, author = Author, description = Description,
                            minApiVersion = "1.0", maxApiVersion = "2.2", dependencies = Array.Empty<string>(),
                            conflicts = Array.Empty<string>(), permissions = Requested, priority = 0, isLegacy = IsLegacy
                        });
                    }
                    string environmentBlock = string.Join("\0", environment.Select(pair => pair.Key + "=" + pair.Value)) + "\0\0";
                    NamedPipeServerStream pipe = IsDll ? null : sandbox.CreatePipe(pipeName);
                    try
                    {
                        uint pid = sandbox.Start(launcher, binary, environmentBlock, IsDll ? "--xcl-plugin-worker" : null,
                            IsDll ? (Action<IntPtr>)(process => pipe = sandbox.CreateLocalPipe(pipeName, process)) : null);
                        using (token.Register(pipe.Dispose))
                            await RunPipeAsync(sandbox, pipe, pid, sessionToken, invoke, progress, token).ConfigureAwait(false);
                    }
                    finally { pipe?.Dispose(); }
                }
            }
            catch (Exception) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
            finally
            {
                if (Directory.Exists(folder))
                {
                    try { Directory.Delete(folder, true); }
                    catch (IOException ex) { AppLog.Warn("已结束插件会话，临时目录暂未清理：" + ex.Message); }
                    catch (UnauthorizedAccessException ex) { AppLog.Warn("已结束插件会话，临时目录暂未清理：" + ex.Message); }
                }
            }
        }

        private static string CurrentPid()
        {
            using (var process = Process.GetCurrentProcess()) return process.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        private async Task RunPipeAsync(PluginAppContainer sandbox, NamedPipeServerStream pipe, uint pid, string sessionToken,
            Func<string, object> invoke, IProgress<string> progress, CancellationToken token)
        {
            progress?.Report("沙盒已启动，正在等待插件握手…");
            using (var handshake = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                handshake.CancelAfter(TimeSpan.FromSeconds(IsDll ? 30 : 15));
                using (handshake.Token.Register(pipe.Dispose))
                {
                    try
                    {
                        using (var watch = CancellationTokenSource.CreateLinkedTokenSource(handshake.Token))
                        {
                            var connection = pipe.WaitForConnectionAsync(handshake.Token);
                            var exit = sandbox.WaitForExitAsync(watch.Token);
                            try
                            {
                                if (await Task.WhenAny(connection, exit).ConfigureAwait(false) == exit && !pipe.IsConnected)
                                    throw new IOException("插件在握手前退出，退出码 0x" + (await exit.ConfigureAwait(false)).ToString("X8"));
                                await connection.ConfigureAwait(false);
                            }
                            finally
                            {
                                watch.Cancel();
                                try { await exit.ConfigureAwait(false); }
                                catch (OperationCanceledException) when (watch.IsCancellationRequested) { }
                            }
                        }
                        PluginAppContainer.VerifyClient(pipe, pid);
                        var hello = await ReadFrameAsync(pipe, handshake.Token).ConfigureAwait(false);
                        if (Json.GetStr(hello, "method") != "hello" ||
                            !string.Equals(Json.GetStr(hello, "params.token"), sessionToken, StringComparison.Ordinal))
                            throw new UnauthorizedAccessException("插件未完成有效的会话握手。");
                        await WriteFrameAsync(pipe, Response(hello, new { apiVersion = "2.2", pluginId = Id }),
                            handshake.Token).ConfigureAwait(false);
                    }
                    catch (Exception) when (handshake.IsCancellationRequested && !token.IsCancellationRequested)
                    { throw new TimeoutException("无法在规定时间内完成插件握手。"); }
                }
            }
            progress?.Report("Protocol 1 已连接。");
            try { await ServeAsync(pipe, invoke, progress, token).ConfigureAwait(false); }
            catch (IOException ex) when (!IsDll && ((ex.HResult & 0xffff) == 109 || (ex.HResult & 0xffff) == 232)) { }
        }

        private async Task ServeAsync(NamedPipeServerStream pipe, Func<string, object> invoke, IProgress<string> progress,
            CancellationToken token)
        {
            var grants = new HashSet<string>(SupportedPermissions, StringComparer.OrdinalIgnoreCase);
            var configuration = new Dictionary<string, object>(StringComparer.Ordinal);
            bool ready = !IsDll;
            for (int count = 0; count < 250; count++)
            {
                var request = await ReadFrameAsync(pipe, token).ConfigureAwait(false);
                if (request == null)
                {
                    if (!ready) throw new IOException("DLL 工作进程未完成初始化。");
                    return;
                }
                string method = Json.GetStr(request, "method");
                object data;
                string required;
                switch (method)
                {
                    case "instances.list":
                    case "instances.selected": required = "instances.read"; break;
                    case "worlds.list": required = "worlds.read"; break;
                    case "settings.snapshot": required = "settings.read"; break;
                    case "environment.snapshot": required = IsDll ? "environment.read" : "settings.read"; break;
                    default: required = null; break;
                }
                if (method == "permissions.snapshot")
                    data = IsDll
                        ? Response(request, Requested.Select(permission => new
                        { permission, declared = true, granted = grants.Contains(permission), available = Supported.Contains(permission) }).ToArray())
                        : Response(request, new { granted = grants.ToArray(), requested = Requested, executionMode = "sandbox" });
                else if (method == "worker.ready" && IsDll)
                {
                    ready = !ready && (IsLegacy || (Json.GetStr(request, "params.pluginId") == Id &&
                        Json.GetStr(request, "params.version") == Version));
                    if (!ready) throw new InvalidDataException("插件运行时的 ID 或版本与审核清单不匹配。");
                    progress?.Report("DLL 插件初始化成功。");
                    data = Response(request, true);
                }
                else if (method == "worker.failed" && IsDll)
                {
                    string message = Json.GetStr(request, "params.message") ?? "";
                    data = Response(request, true);
                    await WriteFrameAsync(pipe, data, token).ConfigureAwait(false);
                    throw new InvalidOperationException("DLL 插件初始化失败。" + message.Substring(0, Math.Min(400, message.Length)));
                }
                else if (method == "log" && IsDll)
                {
                    string message = Json.GetStr(request, "params.message") ?? "";
                    progress?.Report(message.Substring(0, Math.Min(400, message.Length)));
                    data = Response(request, true);
                }
                else if (IsDll && (method == "config.get" || method == "config.set" || method == "config.remove"))
                {
                    string key = Json.GetStr(request, "params.key");
                    if (string.IsNullOrWhiteSpace(key) || key.Length > 128)
                        data = Response(request, null, "InvalidKey", "插件设置键无效。");
                    else if (method == "config.get")
                    {
                        configuration.TryGetValue(key, out object value);
                        data = Response(request, value);
                    }
                    else if (method == "config.remove") data = Response(request, configuration.Remove(key));
                    else
                    {
                        object value = Json.Get(request, "params.value");
                        if (configuration.Count >= 64 && !configuration.ContainsKey(key) || Json.Ser.Serialize(value).Length > 8192)
                            data = Response(request, null, "Limit", "插件设置超过会话容量。");
                        else
                        {
                            configuration[key] = value;
                            data = Response(request, true);
                        }
                    }
                }
                else if (required == null)
                    data = Response(request, null, "Unsupported", "此版本没有提供该插件方法。");
                else if (!grants.Contains(required))
                    data = Response(request, null, "PermissionDenied", "该方法没有获得权限。");
                else
                {
                    try
                    {
                        object value = invoke(method);
                        if (IsDll && method == "instances.list")
                            value = new { revision = 0L, capturedAtUtc = DateTimeOffset.UtcNow.ToString("O"), items = value };
                        data = Response(request, value);
                    }
                    catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is InvalidOperationException)
                    { data = Response(request, null, "OperationFailed", "宿主暂时无法读取此数据。"); }
                }
                progress?.Report("插件请求 · " + method);
                await WriteFrameAsync(pipe, data, token).ConfigureAwait(false);
            }
            throw new InvalidOperationException("插件已达到本次会话的请求数量上限。");
        }

        private static object Response(Dictionary<string, object> request, object result, string code = null, string message = null)
        {
            if (code == null)
            {
                return new { protocol = 1, kind = "response", id = Json.GetStr(request, "id"), ok = true, result };
            }
            return new { protocol = 1, kind = "response", id = Json.GetStr(request, "id"), ok = false, error = new { code, message } };
        }

        private static async Task<Dictionary<string, object>> ReadFrameAsync(Stream stream, CancellationToken token)
        {
            var header = new byte[4];
            if (!await ReadExactlyAsync(stream, header, token).ConfigureAwait(false)) return null;
            int length = BitConverter.ToInt32(header, 0);
            if (length < 2 || length > MaxFrame) throw new InvalidDataException("插件帧长度无效。");
            var content = new byte[length];
            if (!await ReadExactlyAsync(stream, content, token).ConfigureAwait(false)) throw new EndOfStreamException();
            var serializer = new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = MaxFrame, RecursionLimit = 32 };
            var parsed = serializer.Deserialize<Dictionary<string, object>>(new UTF8Encoding(false, true).GetString(content));
            if (!(Json.Get(parsed, "protocol") is int version) || version != 1 || Json.GetStr(parsed, "kind") != "request" ||
                !(Json.Get(parsed, "id") is string id) || id.Length == 0 || id.Length > 128 ||
                !(Json.Get(parsed, "method") is string method) || method.Length == 0 || method.Length > 128)
                throw new InvalidDataException("插件请求帧不符合 Protocol 1。");
            return parsed;
        }

        private static async Task<bool> ReadExactlyAsync(Stream stream, byte[] buffer, CancellationToken token)
        {
            int offset = 0;
            while (offset < buffer.Length)
            {
                int read = await stream.ReadAsync(buffer, offset, buffer.Length - offset, token).ConfigureAwait(false);
                if (read == 0)
                {
                    if (offset != 0) throw new EndOfStreamException("插件帧不完整。");
                    return false;
                }
                offset += read;
            }
            return true;
        }

        private static async Task WriteFrameAsync(Stream stream, object payload, CancellationToken token)
        {
            var serializer = new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = MaxFrame, RecursionLimit = 32 };
            byte[] content = Encoding.UTF8.GetBytes(serializer.Serialize(payload));
            if (content.Length > MaxFrame) throw new InvalidDataException("插件响应超过 1 MiB。");
            var header = BitConverter.GetBytes(content.Length);
            await stream.WriteAsync(header, 0, header.Length, token).ConfigureAwait(false);
            await stream.WriteAsync(content, 0, content.Length, token).ConfigureAwait(false);
        }

        private static void Extract(ZipArchive archive, string destination)
        {
            if (archive.Entries.Count > 512 || archive.Entries.Sum(entry => entry.Length) > MaxPackage)
                throw new InvalidDataException("插件包解压后超过大小或文件数量上限。");
            var invalid = Path.GetInvalidFileNameChars();
            foreach (var entry in archive.Entries)
            {
                string relative = entry.FullName.Replace('\\', '/').TrimEnd('/');
                string target = Path.Combine(destination, relative);
                if (relative.Split('/').Any(part => part.Length == 0 || part == "." || part == ".." ||
                    part.TrimEnd(' ', '.') != part || part.IndexOfAny(invalid) >= 0 ||
                    Regex.IsMatch(part, @"\A(?:CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])(?:\.|\z)", RegexOptions.IgnoreCase)) ||
                    !ModpackInstaller.IsInside(destination, target))
                    throw new InvalidDataException("插件包包含不合法的文件路径。");
                if (string.IsNullOrEmpty(entry.Name)) Directory.CreateDirectory(target);
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    entry.ExtractToFile(target);
                }
            }
        }

        private static void GrantDirectory(string path, SecurityIdentifier sid, FileSystemRights rights, InheritanceFlags inheritance)
        {
            var security = Directory.GetAccessControl(path);
            security.AddAccessRule(new FileSystemAccessRule(sid, rights, inheritance, PropagationFlags.None, AccessControlType.Allow));
            Directory.SetAccessControl(path, security);
        }
    }
}
