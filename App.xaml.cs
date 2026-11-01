using System;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace XCraft
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            foreach (string arg in e.Args ?? new string[0])
            {
                if (string.Equals(arg, "--dumpplan", StringComparison.OrdinalIgnoreCase))
                {
                    // 只拼启动参数并落盘到 logs\launch-*.log，不启动任何游戏进程
                    Shutdown(Core.LaunchProbe.Dump());
                    return;
                }

                if (arg.StartsWith("--multick", StringComparison.OrdinalIgnoreCase))
                {
                    // 不启动任何游戏：只用假进程快照把多开判定跑一遍，判定依据写 logs\multi-*.log
                    string ckDir = arg.Length > 9 ? arg.Substring(9).TrimStart('=').Trim('"') : null;
                    Shutdown(Core.MultiCheck.Run(ckDir));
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
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            MessageBox.Show(e.Exception.Message, "X Craft Launcher 出错", MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
        }
    }
}
