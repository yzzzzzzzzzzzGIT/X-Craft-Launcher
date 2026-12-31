using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace XCraft
{
    public partial class App : Application
    {
        static App()
        {
            AppDomain.CurrentDomain.AssemblyResolve += Core.EmbeddedWebView.ResolveAssembly;
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            foreach (string arg in e.Args ?? new string[0])
            {
                const string pluginArgument = "--plugin-api=";
                if (arg.StartsWith(pluginArgument, StringComparison.OrdinalIgnoreCase))
                {
                    string path = arg.Substring(pluginArgument.Length).Trim('"');
                    try { Shutdown(string.IsNullOrWhiteSpace(path) ? 2 : Core.LauncherPlugins.RunRequest(path)); }
                    catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is UnauthorizedAccessException)
                    { Shutdown(2); }
                    return;
                }
                const string workerArgument = "--terracotta-worker=";
                if (arg.StartsWith(workerArgument, StringComparison.Ordinal))
                {
                    int result = Guid.TryParseExact(arg.Substring(workerArgument.Length), "N", out Guid channel)
                        ? Task.Run(() => Core.TerracottaBroker.RunWorkerAsync(channel)).GetAwaiter().GetResult() : 1;
                    Shutdown(result);
                    return;
                }

                if (string.Equals(arg, "--dumpplan", StringComparison.OrdinalIgnoreCase))
                {
                    // 只拼启动参数并落盘到 logs\launch-*.log，不启动任何游戏进程
                    Shutdown(Core.LaunchProbe.Dump());
                    return;
                }

                if (arg.StartsWith("--jdkinstall=", StringComparison.OrdinalIgnoreCase))
                {
                    int major;
                    if (!int.TryParse(arg.Substring(13), out major)) major = 25;
                    Shutdown(Core.JdkInstaller.InstallCli(major));
                    return;
                }

                if (arg.StartsWith("--jdkcheck=", StringComparison.OrdinalIgnoreCase))
                {
                    // 抓 Java 下载链路的实际 URL 与响应码，写 logs\jdkcheck.log
                    int major;
                    if (!int.TryParse(arg.Substring(11), out major)) major = 25;
                    Shutdown(Core.JdkInstaller.Probe(major));
                    return;
                }

                string mode = null;
                string prefix = null;
                if (arg.StartsWith("--netcheck=", StringComparison.OrdinalIgnoreCase)) { mode = "netcheck"; prefix = "--netcheck="; }
                else if (arg.StartsWith("--dlcheck=", StringComparison.OrdinalIgnoreCase)) { mode = "dlcheck"; prefix = "--dlcheck="; }
                else if (arg.StartsWith("--selftest=", StringComparison.OrdinalIgnoreCase)) { mode = "selftest"; prefix = "--selftest="; }
                if (mode == null) continue;

                string dir = arg.Substring(prefix.Length).Trim('"');
                if (string.IsNullOrEmpty(dir))
                    dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "selftest");

                int code;
                string log = Path.Combine(dir, mode + ".log");
                if (mode == "netcheck") code = Core.SelfTest.RunNetwork(dir, log);
                else if (mode == "dlcheck") code = Core.SelfTest.RunDownload(dir, log);
                else code = Core.SelfTest.Run(dir, log);

                Shutdown(code);
                return;
            }

            base.OnStartup(e);
            DispatcherUnhandledException += OnDispatcherUnhandledException;
            MainWindow = new MainWindow();
            MainWindow.Show();
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            MessageBox.Show(e.Exception.Message, "X Craft Launcher 出错", MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
        }
    }
}
