using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace XCraft.Core
{
    public class LanHint
    {
        public int Port { get; set; }
        public bool HasPort { get; set; }
        public bool Reachable { get; set; }
        public string Source { get; set; }
        public readonly List<string> Addresses = new List<string>();
        public readonly List<string> Lines = new List<string>();

        public string Text => string.Join(Environment.NewLine, Lines);
    }

    /// <summary>
    /// 只做「端口 / 局域网提示」这一层：从 latest.log 或 server.properties 认出局域网端口，
    /// 列出本机 IPv4、试连一下 127.0.0.1:端口、给出连接与防火墙提示。
    /// PCL 的联机房间（EasyTier + 私有发现服务）不在这里复刻，见 PageLinkMain.cs:1059-1114。
    /// </summary>
    public static class LanHelper
    {
        private static readonly Regex[] PortPatterns =
        {
            new Regex(@"Started serving on (\d{2,5})", RegexOptions.IgnoreCase),
            new Regex(@"Local game hosted on port (\d{2,5})", RegexOptions.IgnoreCase),
            new Regex(@"Started on port (\d{2,5})", RegexOptions.IgnoreCase),
            new Regex(@"Listening on (?:port )?(\d{2,5})", RegexOptions.IgnoreCase)
        };

        public static int? DetectLanPort(string instanceDir)
        {
            if (string.IsNullOrEmpty(instanceDir)) return null;

            string log = Path.Combine(instanceDir, "logs", "latest.log");
            if (File.Exists(log))
            {
                string text = ReadTail(log, 256 * 1024);
                foreach (Regex pattern in PortPatterns)
                {
                    var matches = pattern.Matches(text);
                    if (matches.Count == 0) continue;
                    int port;
                    if (int.TryParse(matches[matches.Count - 1].Groups[1].Value, out port) && port > 0 && port < 65536)
                        return port;
                }
            }

            string props = Path.Combine(instanceDir, "server.properties");
            if (File.Exists(props))
            {
                foreach (string line in File.ReadAllLines(props))
                {
                    string trimmed = line.Trim();
                    if (!trimmed.StartsWith("server-port", StringComparison.OrdinalIgnoreCase)) continue;
                    string value = trimmed.Substring(trimmed.IndexOf('=') + 1).Trim();
                    int port;
                    if (int.TryParse(value, out port) && port > 0 && port < 65536) return port;
                }
            }
            return null;
        }

        public static List<string> LocalIpv4()
        {
            var list = new List<string>();
            try
            {
                foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (UnicastIPAddressInformation info in nic.GetIPProperties().UnicastAddresses)
                    {
                        if (info.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        string ip = info.Address.ToString();
                        if (ip.StartsWith("169.254.", StringComparison.Ordinal)) continue;
                        if (!list.Contains(ip)) list.Add(ip);
                    }
                }
            }
            catch
            {
            }
            if (list.Count == 0) list.Add("127.0.0.1");
            return list;
        }

        public static bool Probe(string host, int port, int timeoutMs = 600)
        {
            try
            {
                using (var client = new TcpClient())
                {
                    IAsyncResult task = client.BeginConnect(host ?? "127.0.0.1", port, null, null);
                    if (!task.AsyncWaitHandle.WaitOne(timeoutMs)) return false;
                    client.EndConnect(task);
                    return client.Connected;
                }
            }
            catch
            {
                return false;
            }
        }

        /// <summary>把能给的提示一次说清楚：端口、地址、连通性、该注意什么。</summary>
        public static LanHint Describe(string instanceDir)
        {
            var hint = new LanHint();
            int? port = DetectLanPort(instanceDir);
            if (port.HasValue)
            {
                hint.Port = port.Value;
                hint.HasPort = true;
                hint.Source = File.Exists(Path.Combine(instanceDir, "logs", "latest.log")) ? "logs/latest.log" : "server.properties";
                hint.Reachable = Probe("127.0.0.1", hint.Port);

                foreach (string ip in LocalIpv4())
                    hint.Addresses.Add(ip + ":" + hint.Port);
                hint.Addresses.Add("127.0.0.1:" + hint.Port);
            }
            else
            {
                foreach (string ip in LocalIpv4())
                    hint.Addresses.Add(ip);
            }

            var lines = hint.Lines;
            lines.Add("端口映射 / 局域网提示（不含 PCL 的联机房间协议）");

            if (hint.HasPort)
            {
                lines.Add(string.Format("· 认出局域网端口 {0}（来源 {1}），本机回环{2}", hint.Port, hint.Source,
                    hint.Reachable ? "可以连上" : "没连上（游戏可能已退出，或端口被占）"));
                lines.Add("· 同一个 WiFi / 交换机下，别人在「多人游戏 → 直接连接」里填：");
                foreach (string address in hint.Addresses) lines.Add("    " + address);
            }
            else
            {
                lines.Add("· 没找到局域网端口。单人游戏里按 Esc →「对局域网开放」后，这里再看一次就能读到端口。");
                lines.Add("· 本机可用地址：" + string.Join("、", hint.Addresses));
            }

            lines.Add("· 连不上先查三件事：同一局域网、Windows 防火墙放行 javaw.exe、双方游戏版本和模组完全一致。");
            lines.Add("· 跨网络（不在同一个局域网）需要端口映射或内网穿透；本启动器不做 UDP 打洞，也不做 PCL 的联机房间。");
            return hint;
        }

        private static string ReadTail(string path, int maxBytes)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    long start = Math.Max(0, stream.Length - maxBytes);
                    stream.Seek(start, SeekOrigin.Begin);
                    using (var reader = new StreamReader(stream))
                        return reader.ReadToEnd();
                }
            }
            catch
            {
                return "";
            }
        }
    }
}
