using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Web.WebView2.Core;

namespace XCraft.Core
{
    internal static class EmbeddedWebView
    {
        private static bool _loaderConfigured;

        internal static Assembly ResolveAssembly(object sender, ResolveEventArgs args)
        {
            string name = new AssemblyName(args.Name).Name;
            if (name != "Microsoft.Web.WebView2.Core" && name != "Microsoft.Web.WebView2.Wpf")
                return null;

            string file = name + ".dll";
            return Assembly.LoadFrom(Materialize("WebView2." + file, file));
        }

        internal static void EnsureLoader()
        {
            if (_loaderConfigured) return;

            string architecture;
            switch (RuntimeInformation.ProcessArchitecture)
            {
                case Architecture.X64: architecture = "x64"; break;
                case Architecture.X86: architecture = "x86"; break;
                case Architecture.Arm64: architecture = "arm64"; break;
                default: throw new PlatformNotSupportedException("此架构没有可用的 WebView2 加载器。");
            }
            const string file = "WebView2Loader.dll";
            string path = Materialize("WebView2." + architecture + "." + file, file);
            CoreWebView2Environment.SetLoaderDllFolderPath(Path.GetDirectoryName(path));
            _loaderConfigured = true;
        }

        private static string Materialize(string resourceName, string file)
        {
            byte[] bytes;
            using (var source = typeof(EmbeddedWebView).Assembly.GetManifestResourceStream(resourceName))
            {
                if (source == null) throw new IOException("启动器缺少内置 WebView2 组件：" + file);
                using (var buffer = new MemoryStream())
                {
                    source.CopyTo(buffer);
                    bytes = buffer.ToArray();
                }
            }

            // 内容变化时使用新目录，旧版本正在运行也不会锁住更新后的组件。
            string fingerprint;
            using (var sha = SHA256.Create())
                fingerprint = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");

            string directory = Path.Combine(Config.DataDirectory, "WebView2Sdk", fingerprint);
            string path = Path.Combine(directory, file);
            if (File.Exists(path) && bytes.SequenceEqual(File.ReadAllBytes(path))) return path;

            Directory.CreateDirectory(directory);
            string staging = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllBytes(staging, bytes);
                if (File.Exists(path)) File.Replace(staging, path, null);
                else File.Move(staging, path);
            }
            catch (IOException) when (File.Exists(path) && bytes.SequenceEqual(File.ReadAllBytes(path)))
            {
                // 另一个启动器实例已发布同一组件。
            }
            finally
            {
                File.Delete(staging);
            }
            return path;
        }
    }
}
