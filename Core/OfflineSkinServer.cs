using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace XCraft.Core
{
    // A loopback-only Yggdrasil texture source for the selected offline profile.
    // It does not implement login, account changes, or multiplayer session endpoints.
    internal sealed class OfflineSkinServer : IDisposable
    {
        private const string ProfilePrefix = "/sessionserver/session/minecraft/profile/";
        private readonly TcpListener _listener = new TcpListener(IPAddress.Loopback, 0);
        private readonly byte[] _skin;
        private readonly string _texturePath;
        private readonly byte[] _metadata;
        private readonly byte[] _profile;
        private readonly string _profilePath;

        public string Address { get; }
        public string Prefetched => Convert.ToBase64String(_metadata);

        public OfflineSkinServer(string name, string id, bool slim, byte[] skin)
        {
            _skin = skin;
            _profilePath = ProfilePrefix + id;
            _texturePath = "/textures/" + Guid.NewGuid().ToString("N");
            _listener.Start();
            try
            {
                Address = "http://127.0.0.1:" + ((IPEndPoint)_listener.LocalEndpoint).Port;
                using (var signer = new RSACryptoServiceProvider(2048) { PersistKeyInCsp = false })
                {
                    _metadata = JsonBytes(new
                    {
                        meta = new { serverName = "X Craft Launcher", implementationName = "XCraft Offline Skin" },
                        skinDomains = new[] { "127.0.0.1" },
                        signaturePublickey = PublicKeyPem(signer.ExportParameters(false))
                    });
                    var texture = slim
                        ? (object)new { url = Address + _texturePath, metadata = new { model = "slim" } }
                        : new { url = Address + _texturePath };
                    string value = Convert.ToBase64String(JsonBytes(new
                    {
                        timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                        profileId = id,
                        profileName = name,
                        textures = new { SKIN = texture }
                    }));
                    string signature = Convert.ToBase64String(signer.SignData(Encoding.UTF8.GetBytes(value),
                        CryptoConfig.MapNameToOID("SHA1")));
                    _profile = JsonBytes(new { id, name, properties = new[] { new { name = "textures", value, signature } } });
                }
                _ = ListenAsync();
            }
            catch
            {
                _listener.Stop();
                throw;
            }
        }

        private async Task ListenAsync()
        {
            try
            {
                while (true)
                {
                    using (var client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false))
                    {
                        client.ReceiveTimeout = 2000;
                        client.SendTimeout = 2000;
                        try { Reply(client.GetStream()); }
                        catch (IOException) { }
                        catch (SocketException) { }
                    }
                }
            }
            catch (ObjectDisposedException) { }
            catch (SocketException) { }
            catch (InvalidOperationException) { }
        }

        private void Reply(Stream stream)
        {
            var header = new byte[8192];
            int count = 0;
            while (count < header.Length)
            {
                int next = stream.ReadByte();
                if (next < 0) return;
                header[count++] = (byte)next;
                if (count >= 4 && header[count - 4] == 13 && header[count - 3] == 10
                    && header[count - 2] == 13 && header[count - 1] == 10) break;
            }

            string firstLine = Encoding.ASCII.GetString(header, 0, count).Split('\n')[0];
            string[] request = firstLine.Split(' ');
            if (request.Length < 3 || (request[0] != "GET" && request[0] != "HEAD")) return;
            string path = request[1].Split('?')[0];
            byte[] body = Array.Empty<byte>();
            string status = "404 Not Found";
            string contentType = "application/json";
            if (path == "/")
            {
                body = _metadata;
                status = "200 OK";
            }
            else if (string.Equals(path, _profilePath, StringComparison.OrdinalIgnoreCase))
            {
                body = _profile;
                status = "200 OK";
            }
            else if (path == _texturePath)
            {
                body = _skin;
                contentType = "image/png";
                status = "200 OK";
            }

            byte[] response = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\nContent-Type: " + contentType +
                "\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n");
            stream.Write(response, 0, response.Length);
            if (request[0] == "GET") stream.Write(body, 0, body.Length);
        }

        private static byte[] JsonBytes(object value) => Encoding.UTF8.GetBytes(Json.Ser.Serialize(value));

        private static string PublicKeyPem(RSAParameters key)
        {
            // SubjectPublicKeyInfo for the authlib-injector metadata.
            byte[] algorithm = { 0x30, 0x0d, 0x06, 0x09, 0x2a, 0x86, 0x48, 0x86, 0xf7, 0x0d, 0x01, 0x01, 0x01, 0x05, 0x00 };
            byte[] modulus = key.Modulus;
            if ((modulus[0] & 0x80) != 0) modulus = new byte[] { 0 }.Concat(modulus).ToArray();
            byte[] rsaKey = Der(0x30, Der(0x02, modulus).Concat(Der(0x02, key.Exponent)).ToArray());
            byte[] publicKey = Der(0x30, algorithm.Concat(Der(0x03, new byte[] { 0 }.Concat(rsaKey).ToArray())).ToArray());
            return "-----BEGIN PUBLIC KEY-----\n" +
                Convert.ToBase64String(publicKey, Base64FormattingOptions.InsertLineBreaks) + "\n-----END PUBLIC KEY-----";
        }

        private static byte[] Der(byte tag, byte[] value)
        {
            int size = value.Length;
            // An RSA-2048 public key fits in two bytes of DER length.
            byte[] header = size < 128 ? new byte[] { tag, (byte)size }
                : size < 256 ? new byte[] { tag, 0x81, (byte)size }
                : new byte[] { tag, 0x82, (byte)(size >> 8), (byte)size };
            return header.Concat(value).ToArray();
        }

        public void Dispose() => _listener.Stop();
    }
}
