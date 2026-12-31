using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;

namespace XCraft.Core
{
    internal sealed class TerracottaBroker : IDisposable
    {
        private readonly Terracotta _local = new Terracotta();
        private NamedPipeServerStream _connection;
        private Uri _lobby;

        internal async Task<Uri> StartAsync(CancellationToken token)
        {
            if (IsAdministrator()) return await _local.StartAsync(token);
            if (_lobby != null && await Terracotta.IsLobbyAvailableAsync(_lobby, token)) return _lobby;
            Dispose();
            token.ThrowIfCancellationRequested();

            var channel = Guid.NewGuid();
            var security = new PipeSecurity();
            using (var identity = WindowsIdentity.GetCurrent())
                security.AddAccessRule(new PipeAccessRule(identity.User, PipeAccessRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                PipeAccessRights.FullControl, AccessControlType.Allow));
            var connection = new NamedPipeServerStream(PipeName(channel), PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
            _connection = connection;
            try
            {
                var start = new ProcessStartInfo(typeof(TerracottaBroker).Assembly.Location, "--terracotta-worker=" + channel.ToString("N"))
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory
                };
                await Task.Run(() => { Process.Start(start)?.Dispose(); }, token);

                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(20));
                    await connection.WaitForConnectionAsync(timeout.Token);
                    byte[] reply = new byte[sizeof(int)];
                    int received = 0;
                    while (received < reply.Length)
                    {
                        int read = await connection.ReadAsync(reply, received, reply.Length - received, timeout.Token);
                        if (read == 0) throw new IOException("陶瓦联机未能启动，请检查启动器日志。");
                        received += read;
                    }
                    int port = BitConverter.ToInt32(reply, 0);
                    if (port < 1 || port > 65535) throw new IOException("陶瓦联机返回了无效端口。");
                    var lobby = new Uri("http://127.0.0.1:" + port + "/");
                    if (!await Terracotta.IsLobbyAvailableAsync(lobby, timeout.Token))
                        throw new IOException("无法连接陶瓦联机服务。");
                    return _lobby = lobby;
                }
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                Dispose();
                throw new IOException("已取消陶瓦联机的管理员授权，可点击「重新加载」重试。", ex);
            }
            catch (OperationCanceledException ex) when (!token.IsCancellationRequested)
            {
                Dispose();
                throw new TimeoutException("等待陶瓦联机启动超时。", ex);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal static async Task<int> RunWorkerAsync(Guid channel)
        {
            if (!IsAdministrator()) return 1;
            try
            {
                // 工作进程只回报端口并监听连接断开。管道客户端禁止服务端模拟管理员身份。
                using (var connection = new NamedPipeClientStream(".", PipeName(channel), PipeDirection.InOut,
                    PipeOptions.Asynchronous, TokenImpersonationLevel.Identification))
                using (var lifetime = new CancellationTokenSource())
                using (var terracotta = new Terracotta())
                {
                    await connection.ConnectAsync(10000);
                    var disconnected = connection.ReadAsync(new byte[1], 0, 1);
                    var ready = terracotta.StartAsync(lifetime.Token);
                    if (await Task.WhenAny(ready, disconnected) == disconnected)
                    {
                        lifetime.Cancel();
                        try { await ready; }
                        catch (OperationCanceledException) { }
                        return 0;
                    }
                    byte[] reply = BitConverter.GetBytes((await ready).Port);
                    await connection.WriteAsync(reply, 0, reply.Length);
                    await disconnected;
                    return 0;
                }
            }
            catch (Exception ex)
            {
                AppLog.Info("陶瓦联机工作进程：" + ex.Message);
                return 1;
            }
        }

        private static string PipeName(Guid channel) => "XCraft-Terracotta-" + channel.ToString("N");

        private static bool IsAdministrator()
        {
            using (var identity = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }

        public void Dispose()
        {
            _lobby = null;
            _connection?.Dispose();
            _connection = null;
            _local.Dispose();
        }
    }
}
