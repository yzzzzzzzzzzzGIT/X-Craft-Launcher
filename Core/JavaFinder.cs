using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace XCraft.Core
{
    public class JavaEntry
    {
        public string Path { get; set; }
        public string Version { get; set; }
        public int Major { get; set; }

        public string Display => $"{Version}  ·  {Path}";

        public override string ToString() => Display;
    }

    public static class JavaFinder
    {
        /// <summary>按 JAVA_HOME → PATH → 注册表 → 常见安装目录 → 游戏自带 runtime 的顺序收集 javaw.exe。</summary>
        public static List<JavaEntry> FindAll(string mcDir)
        {
            var paths = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void Add(string path)
            {
                if (string.IsNullOrWhiteSpace(path)) return;
                path = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
                if (!File.Exists(path)) return;
                if (!string.Equals(Path.GetFileName(path), "javaw.exe", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(Path.GetFileName(path), "java.exe", StringComparison.OrdinalIgnoreCase)) return;
                if (seen.Add(path)) paths.Add(path);
            }

            Add(Path.Combine(Environment.GetEnvironmentVariable("JAVA_HOME") ?? "", "bin", "javaw.exe"));

            foreach (string seg in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                if (string.IsNullOrWhiteSpace(seg)) continue;
                Add(Path.Combine(seg, "javaw.exe"));
                Add(Path.Combine(seg, "java.exe"));
            }

            foreach (RegistryHive hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
            {
                foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                {
                    try
                    {
                        using (var baseKey = RegistryKey.OpenBaseKey(hive, view))
                        {
                            foreach (string sub in new[]
                            {
                                @"SOFTWARE\JavaSoft\JDK",
                                @"SOFTWARE\JavaSoft\Java Development Kit",
                                @"SOFTWARE\JavaSoft\Java Runtime Environment",
                                @"SOFTWARE\Eclipse Adoptium\JDK",
                                @"SOFTWARE\Eclipse Foundation\JDK"
                            })
                            {
                                using (var key = baseKey.OpenSubKey(sub))
                                {
                                    if (key == null) continue;
                                    foreach (string name in key.GetSubKeyNames())
                                    {
                                        using (var ver = key.OpenSubKey(name))
                                        {
                                            var home = ver?.GetValue("JavaHome") as string;
                                            if (!string.IsNullOrEmpty(home))
                                                Add(Path.Combine(home, "bin", "javaw.exe"));
                                        }
                                    }
                                }
                            }
                        }
                    }
                    catch
                    {
                    }
                }
            }

            foreach (string root in new[]
            {
                @"C:\Program Files\Java",
                @"C:\Program Files (x86)\Java",
                @"C:\Program Files\Eclipse Adoptium",
                @"C:\Program Files\Microsoft",
                @"C:\Program Files\Zulu",
                @"C:\Program Files\BellSoft",
                @"C:\Program Files\Amazon Corretto"
            })
            {
                try
                {
                    if (!Directory.Exists(root)) continue;
                    foreach (string sub in Directory.GetDirectories(root))
                        Add(Path.Combine(sub, "bin", "javaw.exe"));
                }
                catch
                {
                }
            }

            // 游戏自带 Java：所选目录 + 默认 %APPDATA%\.minecraft 的 runtime
            foreach (string root in new[]
            {
                mcDir ?? "",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft")
            })
            {
                try
                {
                    string runtime = Path.Combine(root, "runtime");
                    if (!Directory.Exists(runtime)) continue;
                    foreach (string exe in Directory.GetFiles(runtime, "javaw.exe", SearchOption.AllDirectories))
                        Add(exe);
                }
                catch
                {
                }
            }

            // 启动器自己下好的 Java：<启动器目录>\runtime\**
            try
            {
                if (Directory.Exists(JdkInstaller.RuntimeRoot))
                {
                    foreach (string exe in Directory.GetFiles(JdkInstaller.RuntimeRoot, "javaw.exe", SearchOption.AllDirectories))
                        Add(exe);
                }
            }
            catch
            {
            }

            var list = new List<JavaEntry>();
            foreach (string path in paths)
            {
                var entry = new JavaEntry { Path = path };
                int major = 0;
                string ver = ProbeVersion(path, out major);
                entry.Version = ver;
                entry.Major = major;
                list.Add(entry);
            }

            list.Sort((a, b) => b.Major.CompareTo(a.Major));
            return list;
        }

        private static readonly Dictionary<string, bool> BitCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// java.exe / javaw.exe 是不是 32 位（读 PE 头 Machine 字段）。
        /// 32 位 JVM 的堆上限只有 1.5G 左右，-Xmx 超过它 JVM 直接起不来。
        /// </summary>
        public static bool Is32Bit(string javaPath)
        {
            if (string.IsNullOrEmpty(javaPath)) return false;
            bool cached;
            if (BitCache.TryGetValue(javaPath, out cached)) return cached;

            bool bit32 = false;
            try
            {
                if (File.Exists(javaPath))
                {
                    using (var fs = new FileStream(javaPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (var reader = new BinaryReader(fs))
                    {
                        fs.Seek(0x3C, SeekOrigin.Begin);
                        int peOffset = reader.ReadInt32();
                        if (peOffset > 0 && peOffset < fs.Length - 6)
                        {
                            fs.Seek(peOffset, SeekOrigin.Begin);
                            uint signature = reader.ReadUInt32();
                            ushort machine = reader.ReadUInt16();
                            if (signature == 0x00004550) bit32 = machine == 0x014C;
                        }
                    }
                }
            }
            catch
            {
                bit32 = false;
            }
            BitCache[javaPath] = bit32;
            return bit32;
        }

        private static string ProbeVersion(string javaPath, out int major)        {
            major = 0;
            try
            {
                var psi = new ProcessStartInfo(javaPath, "-version")
                {
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true
                };
                using (var p = Process.Start(psi))
                {
                    string text = p.StandardError.ReadToEnd() + p.StandardOutput.ReadToEnd();
                    p.WaitForExit(4000);
                    var m = Regex.Match(text, "version \"([^\"]+)\"");
                    if (!m.Success) return "未知";
                    string raw = m.Groups[1].Value;
                    var nums = Regex.Matches(raw, @"\d+");
                    if (nums.Count > 0)
                    {
                        int first = int.Parse(nums[0].Value);
                        major = first == 1 && nums.Count > 1 ? int.Parse(nums[1].Value) : first;
                    }
                    return raw;
                }
            }
            catch
            {
                return "未知";
            }
        }
    }
}
