using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace XCraft.Core
{
    internal sealed class Terracotta : IDisposable
    {
        private static readonly HttpClient Client = new HttpClient(new HttpClientHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false
        })
        {
            Timeout = TimeSpan.FromSeconds(3)
        };

        private SafeFileHandle _job;
        private Process _process;
        private string _sessionDirectory;
        private Uri _lobby;

        internal async Task<Uri> StartAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (_lobby != null && _process != null && !_process.HasExited) return _lobby;
            Dispose();
            if (!Environment.Is64BitOperatingSystem) throw new PlatformNotSupportedException("陶瓦联机需要 64 位 Windows。");

            string platform = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "windows-arm64" : "windows-x64";
            string session = Path.Combine(Path.GetTempPath(), "XCraft-Terracotta-" + Guid.NewGuid().ToString("N"));
            string reply = Path.Combine(session, "lobby.json");
            try
            {
                Directory.CreateDirectory(session);
                _sessionDirectory = session;
                string executable = ExtractComponent(platform, "terracotta.exe", session);
                ExtractComponent(platform, "VCRUNTIME140.DLL", session);
                ExtractComponent("license", "LICENSE.txt", session);
                ExtractComponent("license", "NOTICE.txt", session);

                // 直接启动上游工作进程，由 Job 一并管理它启动的 EasyTier 子进程。
                _job = NativeMethods.CreateKillOnCloseJob();
                var start = new ProcessStartInfo(executable, "--hmcl2 " + Launcher.Quote(reply))
                {
                    WorkingDirectory = session,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                // 陶瓦以 TEMP 下的文件锁识别实例。使用独立目录以免接管其他启动器的房间。
                start.EnvironmentVariables["TEMP"] = session;
                start.EnvironmentVariables["TMP"] = session;
                var process = Process.Start(start) ?? throw new IOException("无法启动陶瓦联机组件。");
                _process = process;
                if (!NativeMethods.AssignProcessToJobObject(_job, process.Handle))
                {
                    var error = new Win32Exception(Marshal.GetLastWin32Error());
                    if (!process.HasExited) process.Kill();
                    throw error;
                }

                var clock = Stopwatch.StartNew();
                while (!File.Exists(reply))
                {
                    if (process.HasExited)
                        throw new IOException("陶瓦联机组件启动失败，退出码 " + process.ExitCode + "。");
                    if (clock.Elapsed >= TimeSpan.FromSeconds(10))
                        throw new TimeoutException("陶瓦联机未能启动，请重试。");
                    await Task.Delay(100, token);
                }
                int port = Json.Int(Json.Get(Json.ParseText(File.ReadAllText(reply)), "port"));
                if (port < 1 || port > 65535) throw new IOException("陶瓦联机返回了无效的端口。");

                var lobby = new Uri("http://127.0.0.1:" + port + "/");
                if (!await IsLobbyAvailableAsync(lobby, token))
                    throw new IOException("无法识别陶瓦联机服务。");
                token.ThrowIfCancellationRequested();
                return _lobby = lobby;
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal static async Task<bool> IsLobbyAvailableAsync(Uri lobby, CancellationToken token)
        {
            try
            {
                using (var response = await Client.GetAsync(new Uri(lobby, "meta"), token))
                {
                    if (!response.IsSuccessStatusCode) return false;
                    string metadata = await response.Content.ReadAsStringAsync();
                    return !string.IsNullOrWhiteSpace(Json.GetStr(Json.ParseText(metadata), "easytier_version"));
                }
            }
            catch (HttpRequestException) { return false; }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { return false; }
            catch (ArgumentException) { return false; }
        }

        private static string ExtractComponent(string platform, string name, string directory)
        {
            string path = Path.Combine(directory, name);
            using (var source = typeof(Terracotta).Assembly.GetManifestResourceStream("Terracotta." + platform + "." + name))
            {
                if (source == null) throw new IOException("启动器缺少内置陶瓦组件：" + name);
                using (var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                    source.CopyTo(target);
            }
            return path;
        }

        public void Dispose()
        {
            _lobby = null;
            _job?.Dispose();
            _job = null;
            if (_process != null)
            {
                try { _process.WaitForExit(1000); }
                finally
                {
                    _process.Dispose();
                    _process = null;
                }
            }

            string session = _sessionDirectory;
            _sessionDirectory = null;
            if (session == null) return;
            try { Directory.Delete(session, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
