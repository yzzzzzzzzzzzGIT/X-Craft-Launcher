using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace XCraft.Core
{
    internal sealed class BedrockCatalogVersion
    {
        public string Name { get; set; }
        public Guid UpdateId { get; set; }
        public int Channel { get; set; }
        public string Label => Name + " · " + (Channel == 0 ? "正式版" : Channel == 1 ? "Beta" : "Preview");
        public override string ToString() => Label;
    }

    internal sealed class BedrockHistoricalPackage
    {
        public Uri Url { get; set; }
        public Version PackageVersion { get; set; }
        public string Architecture { get; set; }
        public long Size { get; set; }
        public string Sha256 { get; set; }
    }

    internal static class BedrockHistoricalCatalog
    {
        internal const string CatalogUrl = "https://raw.githubusercontent.com/MCMrARM/mc-w10-versiondb/master/versions.json.min";
        private const string FileInfoRoot = "https://raw.githubusercontent.com/reversedcodes/minecraft-bedrock-meta-database/main/bedrock/client/release/uwp/";
        private const string DeliveryMetadata = "https://fe3.delivery.mp.microsoft.com/ClientWebService/client.asmx/secured";
        private static readonly HttpClient Client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        private static readonly XNamespace Soap = "http://www.w3.org/2003/05/soap-envelope";
        private static readonly XNamespace Addressing = "http://www.w3.org/2005/08/addressing";
        private static readonly XNamespace Update = "http://www.microsoft.com/SoftwareDistribution/Server/ClientWebService";
        private static readonly XNamespace Security = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd";
        private static readonly XNamespace Timestamp = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd";
        private static readonly XNamespace Tickets = "http://schemas.microsoft.com/msus/2014/10/WindowsUpdateAuthorization";

        internal static async Task<IReadOnlyList<BedrockCatalogVersion>> ReadAsync(CancellationToken token)
        {
            return ParseCatalog(await Downloader.GetStringAsync(CatalogUrl, null, token).ConfigureAwait(false));
        }

        internal static IReadOnlyList<BedrockCatalogVersion> ParseCatalog(string text)
        {
            var entries = new System.Web.Script.Serialization.JavaScriptSerializer
            { MaxJsonLength = 2 * 1024 * 1024, RecursionLimit = 8 }.DeserializeObject(text) as object[];
            if (entries == null) throw new InvalidDataException("历史版本目录格式无效。");
            var versions = new List<BedrockCatalogVersion>();
            foreach (var raw in entries)
            {
                var item = Json.Arr(raw);
                if (item == null || item.Length != 3 || !(item[0] is string name) ||
                    !Version.TryParse(name, out _) || !(item[1] is string id) || !Guid.TryParse(id, out var update) ||
                    !(item[2] is int channel) || channel < 0 || channel > 2) continue;
                versions.Add(new BedrockCatalogVersion { Name = name, UpdateId = update, Channel = channel });
            }
            return versions.AsEnumerable().Reverse().GroupBy(item => (item.Name, item.Channel)).Select(group => group.First())
                .OrderByDescending(item => Version.Parse(item.Name)).ThenBy(item => item.Channel).ToList();
        }

        internal static async Task<BedrockHistoricalPackage> ResolveAsync(BedrockCatalogVersion version, string architecture,
            CancellationToken token)
        {
            if (version.Channel != 0) throw new InvalidOperationException("此 Beta / Preview 版本需在商店授权后提供签名安装包。");
            if (!Version.TryParse(version.Name, out _) || !new[] { "x64", "x86", "arm64" }.Contains(architecture))
                throw new ArgumentException("历史版本或架构无效。");
            string manifest = await Downloader.GetStringAsync(FileInfoRoot + version.Name + ".json", null, token).ConfigureAwait(false);
            var package = ParseFileInfo(manifest, architecture);
            var identity = new XElement(Update + "UpdateIdentity",
                new XElement(Update + "UpdateID", version.UpdateId.ToString("D")),
                new XElement(Update + "RevisionNumber", package.Revision));
            DateTime utc = DateTime.UtcNow;
            var request = new XDocument(new XElement(Soap + "Envelope",
                new XElement(Soap + "Header",
                    new XElement(Addressing + "Action", new XAttribute(Soap + "mustUnderstand", "1"), Update.NamespaceName + "/GetExtendedUpdateInfo2"),
                    new XElement(Addressing + "MessageID", "urn:uuid:" + Guid.NewGuid().ToString("D")),
                    new XElement(Addressing + "To", new XAttribute(Soap + "mustUnderstand", "1"), DeliveryMetadata),
                    new XElement(Security + "Security", new XAttribute(Soap + "mustUnderstand", "1"),
                        new XElement(Timestamp + "Timestamp", new XElement(Timestamp + "Created", XmlConvert.ToString(utc, XmlDateTimeSerializationMode.Utc)),
                            new XElement(Timestamp + "Expires", XmlConvert.ToString(utc.AddMinutes(5), XmlDateTimeSerializationMode.Utc))),
                        new XElement(Tickets + "WindowsUpdateTicketsToken", new XAttribute(Timestamp + "id", "ClientMSA"),
                            new XElement(Tickets + "TicketType", new XAttribute("Name", "AAD"),
                                new XAttribute("Version", "1.0"), new XAttribute("Policy", "MBI_SSL"))))),
                new XElement(Soap + "Body", new XElement(Update + "GetExtendedUpdateInfo2",
                    new XElement(Update + "updateIDs", identity),
                    new XElement(Update + "infoTypes", new XElement(Update + "XmlUpdateFragmentType", "FileUrl")),
                    new XElement(Update + "deviceAttributes", "E:App=WU&DeviceFamily=Windows.Desktop&InstallationType=Client&OSArchitecture=" +
                        (architecture == "x64" ? "AMD64" : architecture.ToUpperInvariant()))))));
            using (var content = new StringContent(request.ToString(SaveOptions.DisableFormatting), Encoding.UTF8, "application/soap+xml"))
            using (var reply = await Client.PostAsync(DeliveryMetadata, content, token).ConfigureAwait(false))
            {
                if (!reply.IsSuccessStatusCode)
                    throw new IOException("Microsoft 未返回此历史版本的公开下载地址（HTTP " + (int)reply.StatusCode + "）。");
                string replyXml = await reply.Content.ReadAsStringAsync().ConfigureAwait(false);
                var candidates = ReadFileLocations(replyXml).OrderByDescending(item => item.Digest == package.Digest).ToArray();
                foreach (var candidate in candidates.Where(item => item.Digest == package.Digest))
                {
                    package.Entry.Url = candidate.Url;
                    return package.Entry;
                }
                foreach (var candidate in candidates)
                {
                    // Older FE3 responses identify files by SHA-1. Match the known byte count here
                    // and verify the catalog SHA-256 before exposing any downloaded package.
                    try
                    {
                        using (var head = new HttpRequestMessage(HttpMethod.Head, candidate.Url))
                        using (var response = await Client.SendAsync(head, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false))
                        {
                            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength != package.Entry.Size) continue;
                            package.Entry.Url = candidate.Url;
                            return package.Entry;
                        }
                    }
                    catch (HttpRequestException) when (!token.IsCancellationRequested) { }
                }
                throw new InvalidDataException("分发服务没有返回与所选 AppX 匹配的公开下载地址。");
            }
        }

        internal static (BedrockHistoricalPackage Entry, int Revision, string Digest) ParseFileInfo(string text, string architecture)
        {
            var root = Json.ParseText(text);
            var binary = Json.GetObj(root, "binaries.arch." + architecture + ".appx");
            string name = Json.GetStr(binary, "file_name");
            long size = Json.Long(Json.Get(binary, "file_size"));
            string hash = Json.GetStr(binary, "file_hash");
            int revision = Json.Int(Json.Get(binary, "revision"), 1);
            string[] parts = (name ?? "").Split('_');
            if (parts.Length < 4 || parts[0] != "Microsoft.MinecraftUWP" ||
                !Version.TryParse(parts[1], out var version) || parts[2] != architecture ||
                !name.EndsWith(".appx", StringComparison.OrdinalIgnoreCase) || size <= 0 ||
                hash?.Length != 64 || !hash.All(Uri.IsHexDigit) || revision <= 0)
                throw new InvalidDataException("该发布版本没有适用于所选架构的公开 AppX 文件记录。");
            var digest = new byte[32];
            for (int i = 0; i < digest.Length; i++) digest[i] = byte.Parse(hash.Substring(i * 2, 2), NumberStyles.HexNumber);
            return (new BedrockHistoricalPackage { PackageVersion = version, Architecture = architecture, Size = size, Sha256 = hash },
                revision, Convert.ToBase64String(digest));
        }

        internal static IReadOnlyList<(Uri Url, string Digest)> ReadFileLocations(string xml)
        {
            if (xml.Length > 4 * 1024 * 1024) throw new InvalidDataException("分发服务返回的数据过大。");
            using (var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings
            { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 4 * 1024 * 1024 }))
            {
                var document = XDocument.Load(reader);
                var locations = new List<(Uri Url, string Digest)>();
                foreach (var location in document.Descendants().Where(element => element.Name.LocalName == "FileLocation"))
                {
                    string url = location.Elements().FirstOrDefault(element => element.Name.LocalName == "Url")?.Value;
                    string digest = location.Elements().FirstOrDefault(element => element.Name.LocalName == "FileDigest")?.Value;
                    if (string.IsNullOrWhiteSpace(digest) || !Uri.TryCreate(url, UriKind.Absolute, out var candidate) ||
                        (!BedrockLibrary.IsStoreDownload(candidate) && !BedrockLibrary.IsHistoricalDelivery(candidate))) continue;
                    locations.Add((candidate, digest));
                    if (locations.Count == 12) break;
                }
                return locations;
            }
        }
    }
}
