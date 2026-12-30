using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;

namespace ABiasMaterials
{
    internal sealed class WirelessReceivedEventArgs : EventArgs
    {
        public string FullPath { get; set; } = "";
        public string FileName { get; set; } = "";
        public string DeviceId { get; set; } = "";
        public bool WasUpdated { get; set; }
    }

    internal sealed class LanAddressOption
    {
        public string Address { get; set; } = "";
        public string InterfaceName { get; set; } = "";
        public string CategoryLabel { get; set; } = "";
        public bool IsRecommended { get; set; }
        public int Priority { get; set; }
        public string DisplayLabel => $"{Address}（{InterfaceName} · {CategoryLabel}）";
    }

    /// <summary>
    /// Non-admin LAN HTTP receiver using TcpListener + UDP discovery responder.
    /// Avoids HttpListener URL ACL admin requirement on normal Windows lab PCs.
    /// </summary>
    internal sealed class WirelessReceiverServer : IDisposable
    {
        public const int DefaultHttpPort = 18765;
        public const int DiscoveryUdpPort = 18766;
        private const int MaxUploadBytes = 16 * 1024 * 1024;

        private TcpListener tcpListener;
        private UdpClient udpDiscovery;
        private CancellationTokenSource cts;
        private volatile string targetDirectory;
        private readonly SemaphoreSlim connectionSlots = new SemaphoreSlim(8, 8);
        private readonly ConcurrentDictionary<string, object> fileLocks =
            new ConcurrentDictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        private readonly object pairLock = new object();
        private readonly Dictionary<IPAddress, Queue<DateTime>> failures = new Dictionary<IPAddress, Queue<DateTime>>();
        private volatile string requiredCode = "";

        public bool IsRunning { get; private set; }
        public int ListeningPort { get; private set; }
        public bool RequirePairCode => requiredCode != null;

        public void ConfigurePairing(bool required, string code)
        {
            code = (code ?? "").Trim();
            if (required && (code.Length == 0 || code.Length > 8 || code.Any(c => c < '0' || c > '9')))
                throw new ArgumentException("启用校验时，请输入 1 至 8 位数字配对码。");
            requiredCode = required ? code : null;
        }

        private int CheckPairCode(IPAddress ip, string supplied, out string authorizedCode)
        {
            lock (pairLock)
            {
                authorizedCode = requiredCode;
                if (authorizedCode == null) return 200;
                DateTime cutoff = DateTime.UtcNow.AddMinutes(-1);
                if (!failures.TryGetValue(ip, out var attempts))
                {
                    if (failures.Count >= 512)
                    {
                        foreach (var key in failures.Where(p => p.Value.Last() <= cutoff).Select(p => p.Key).ToList())
                            failures.Remove(key);
                        if (failures.Count >= 512) return 429;
                    }
                    attempts = new Queue<DateTime>();
                    failures.Add(ip, attempts);
                }
                while (attempts.Count > 0 && attempts.Peek() <= cutoff) attempts.Dequeue();
                if (attempts.Count >= 5) return 429;
                if (authorizedCode.Length > 0 && string.Equals(authorizedCode, supplied, StringComparison.Ordinal))
                {
                    failures.Remove(ip);
                    return 200;
                }
                attempts.Enqueue(DateTime.UtcNow);
                return 401;
            }
        }

        public event EventHandler<WirelessReceivedEventArgs> FileReceived;
        public event EventHandler<string> LogMessage;

        public static string GenerateRandomPairCode()
        {
            using (var rng = new RNGCryptoServiceProvider())
            {
                var bytes = new byte[2];
                int sample;
                do
                {
                    rng.GetBytes(bytes);
                    sample = BitConverter.ToUInt16(bytes, 0);
                } while (sample >= 63000);
                return (1000 + sample % 9000).ToString(CultureInfo.InvariantCulture);
            }
        }

        public static List<string> GetLocalLanIPv4Addresses()
        {
            return GetLocalLanAddressOptions().Select(o => o.Address).ToList();
        }

        public static List<LanAddressOption> GetLocalLanAddressOptions()
        {
            var results = new List<LanAddressOption>();
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                        ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;

                    foreach (var addr in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (addr.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        string ip = addr.Address.ToString();
                        if (ip.StartsWith("127.") || ip.StartsWith("169.254.")) continue;
                        results.Add(ClassifyLanAddress(ni, ip));
                    }
                }
            }
            catch { }

            var deduped = results
                .GroupBy(o => o.Address, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.OrderBy(o => o.Priority).ThenByDescending(o => o.IsRecommended).First())
                .OrderBy(o => o.Priority)
                .ThenBy(o => o.Address, StringComparer.Ordinal)
                .ToList();

            if (deduped.Count == 0)
            {
                deduped.Add(new LanAddressOption
                {
                    Address = "127.0.0.1",
                    InterfaceName = "本机回环",
                    CategoryLabel = "其他网络",
                    IsRecommended = false,
                    Priority = 999
                });
            }
            return deduped;
        }

        private static LanAddressOption ClassifyLanAddress(NetworkInterface ni, string ip)
        {
            string name = ni.Name ?? "";
            string description = ni.Description ?? "";
            string text = (name + " " + description).ToLowerInvariant();

            if (ContainsAny(text, "mihomo", "clash", "sing-box", "v2ray", "nekobox", "wintun", "meta") ||
                ContainsTunToken(text) ||
                ip.StartsWith("198.18.", StringComparison.Ordinal) ||
                ip.StartsWith("198.19.", StringComparison.Ordinal))
            {
                return new LanAddressOption
                {
                    Address = ip,
                    InterfaceName = name,
                    CategoryLabel = "代理/虚拟网卡，不推荐",
                    IsRecommended = false,
                    Priority = 90
                };
            }

            if (ContainsAny(text, "radmin", "vpn", "wireguard", "openvpn", "tailscale", "zerotier",
                "hamachi", "nordlynx", "tap-windows", "sangfor", "easyconnect"))
            {
                return new LanAddressOption
                {
                    Address = ip,
                    InterfaceName = name,
                    CategoryLabel = "VPN 虚拟网卡，不推荐",
                    IsRecommended = false,
                    Priority = 91
                };
            }

            bool isMobileHotspot = ip.StartsWith("192.168.137.", StringComparison.Ordinal) ||
                text.Contains("wi-fi direct") || text.Contains("本地连接*");

            if (ContainsAny(text, "vethernet", "wsl", "hyper-v", "vmware", "virtualbox", "vbox",
                "docker", "loopback"))
            {
                return new LanAddressOption
                {
                    Address = ip,
                    InterfaceName = name,
                    CategoryLabel = "WSL/虚拟机网卡，不推荐",
                    IsRecommended = false,
                    Priority = 92
                };
            }

            // Check hotspot before the generic "virtual" token, because Windows hotspot adapters
            // are commonly described as "Microsoft Wi-Fi Direct Virtual Adapter".
            if (isMobileHotspot)
            {
                return new LanAddressOption
                {
                    Address = ip,
                    InterfaceName = name,
                    CategoryLabel = "Windows 移动热点，推荐",
                    IsRecommended = true,
                    Priority = 10
                };
            }

            if (text.Contains("virtual"))
            {
                return new LanAddressOption
                {
                    Address = ip,
                    InterfaceName = name,
                    CategoryLabel = "WSL/虚拟机网卡，不推荐",
                    IsRecommended = false,
                    Priority = 92
                };
            }

            if (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
            {
                return new LanAddressOption
                {
                    Address = ip,
                    InterfaceName = name,
                    CategoryLabel = "Wi-Fi/手机热点，推荐",
                    IsRecommended = true,
                    Priority = 20
                };
            }

            if (ni.NetworkInterfaceType == NetworkInterfaceType.Ethernet ||
                ni.NetworkInterfaceType == NetworkInterfaceType.GigabitEthernet ||
                ni.NetworkInterfaceType == NetworkInterfaceType.FastEthernetT ||
                ni.NetworkInterfaceType == NetworkInterfaceType.FastEthernetFx)
            {
                return new LanAddressOption
                {
                    Address = ip,
                    InterfaceName = name,
                    CategoryLabel = "有线局域网，推荐",
                    IsRecommended = true,
                    Priority = 30
                };
            }

            return new LanAddressOption
            {
                Address = ip,
                InterfaceName = name,
                CategoryLabel = "其他网络",
                IsRecommended = false,
                Priority = 50
            };
        }

        private static bool ContainsAny(string text, params string[] tokens)
        {
            foreach (string token in tokens)
            {
                if (text.Contains(token)) return true;
            }
            return false;
        }

        private static bool ContainsTunToken(string text)
        {
            // Match "tun", "tun0" etc. without matching "tunnel" or "wintun".
            return Regex.IsMatch(text, @"(^|[^a-z])tun([^a-z]|$)");
        }

        public void Start(string saveDirectory, bool requirePairCode, string pairCode, int preferredPort = DefaultHttpPort)
        {
            Stop();
            Directory.CreateDirectory(saveDirectory);
            targetDirectory = Path.GetFullPath(saveDirectory);
            ConfigurePairing(requirePairCode, pairCode);

            TcpListener bound = null;
            int chosenPort = preferredPort;
            for (int offset = 0; offset < 20; offset++)
            {
                int port = preferredPort + offset;
                var candidate = new TcpListener(IPAddress.Any, port);
                try
                {
                    candidate.Start();
                    bound = candidate;
                    chosenPort = port;
                    break;
                }
                catch (SocketException)
                {
                    candidate.Stop();
                }
            }

            if (bound == null)
                throw new IOException($"无法在端口 {preferredPort}-{preferredPort + 19} 启动局域网无线接收服务。");

            tcpListener = bound;
            ListeningPort = chosenPort;
            IsRunning = true;

            cts = new CancellationTokenSource();
            var token = cts.Token;
            _ = Task.Run(() => AcceptLoopAsync(bound, token));
            StartUdpDiscoveryResponder(token);
            EmitLog($"无线接收已启动（端口 {ListeningPort}，{(RequirePairCode ? "需配对码" : "局域网直连")}）。");
        }

        public void UpdateDirectory(string saveDirectory)
        {
            if (!string.IsNullOrWhiteSpace(saveDirectory))
            {
                Directory.CreateDirectory(saveDirectory);
                targetDirectory = Path.GetFullPath(saveDirectory);
            }
        }

        public void Stop()
        {
            IsRunning = false;
            try { cts?.Cancel(); } catch { }
            try { tcpListener?.Stop(); } catch { }
            try { udpDiscovery?.Close(); } catch { }
            tcpListener = null;
            udpDiscovery = null;
            cts?.Dispose();
            cts = null;
        }

        public void Dispose() => Stop();

        private void StartUdpDiscoveryResponder(CancellationToken token)
        {
            try
            {
                udpDiscovery = new UdpClient();
                udpDiscovery.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                udpDiscovery.Client.Bind(new IPEndPoint(IPAddress.Any, DiscoveryUdpPort));
                var udp = udpDiscovery;
                _ = Task.Run(async () =>
                {
                    while (!token.IsCancellationRequested)
                    {
                        try
                        {
                            var received = await udp.ReceiveAsync();
                            string msg = Encoding.UTF8.GetString(received.Buffer).Trim();
                            if (msg == "ABIAS_DISCOVER_V1")
                            {
                                string reply = $"{{\"port\":{ListeningPort},\"requiresPairCode\":{(RequirePairCode ? "true" : "false")},\"hostName\":\"{Environment.MachineName.Replace("\"", "")}\"}}";
                                byte[] data = Encoding.UTF8.GetBytes(reply);
                                await udp.SendAsync(data, data.Length, received.RemoteEndPoint);
                            }
                        }
                        catch (ObjectDisposedException) { break; }
                        catch (SocketException) { if (token.IsCancellationRequested) break; }
                        catch { }
                    }
                });
            }
            catch (Exception ex)
            {
                EmitLog($"UDP 自动发现端口占用，仍可通过固定 IP 连接（{ex.Message}）。");
            }
        }

        private async Task AcceptLoopAsync(TcpListener listener, CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try { await connectionSlots.WaitAsync(token); }
                catch (OperationCanceledException) { break; }

                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(); }
                catch (Exception ex) when (ex is SocketException || ex is ObjectDisposedException || ex is InvalidOperationException)
                {
                    connectionSlots.Release();
                    if (token.IsCancellationRequested) break;
                    continue;
                }
                _ = HandleClientAsync(client, token);
            }
        }

        private async Task HandleClientAsync(TcpClient client, CancellationToken token)
        {
            try
            {
                using (client)
                using (var deadline = new CancellationTokenSource(15000))
                using (var linked = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token))
                using (linked.Token.Register(() => client.Close()))
                using (var stream = client.GetStream())
                {
                    try
                    {
                        await ProcessRequestAsync(stream, ((IPEndPoint)client.Client.RemoteEndPoint).Address,
                            targetDirectory, linked.Token);
                    }
                    catch (Exception) when (linked.IsCancellationRequested) { }
                    catch (Exception)
                    {
                        await SendResponseAsync(stream, 500, "Internal Server Error", "Upload failed");
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is SocketException ||
                ex is InvalidOperationException || ex is OperationCanceledException) { }
            finally { connectionSlots.Release(); }
        }

        private async Task ProcessRequestAsync(NetworkStream stream, IPAddress ip, string directory, CancellationToken token)
        {
            var buffer = new byte[65536];
            int received = 0;
            int sepIndex = -1;
            while (received < buffer.Length && sepIndex < 0)
            {
                int read = await stream.ReadAsync(buffer, received, Math.Min(4096, buffer.Length - received), token);
                if (read == 0) return;
                int start = Math.Max(0, received - 3);
                received += read;
                for (int i = start; i <= received - 4; i++)
                {
                    if (buffer[i] == 13 && buffer[i + 1] == 10 && buffer[i + 2] == 13 && buffer[i + 3] == 10)
                    {
                        sepIndex = i;
                        break;
                    }
                }
            }
            if (sepIndex < 0)
            {
                await SendResponseAsync(stream, 431, "Request Header Fields Too Large", "Header too large");
                return;
            }

            string headerText = Encoding.ASCII.GetString(buffer, 0, sepIndex);
            var lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None);
            var reqParts = lines[0].Split(' ');
            if (reqParts.Length < 2)
            {
                await SendResponseAsync(stream, 400, "Bad Request", "Malformed HTTP request");
                return;
            }

            string method = reqParts[0].ToUpperInvariant();
            string path = reqParts[1].Split('?')[0];
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                string key = colon > 0 ? lines[i].Substring(0, colon) : "";
                if (key.Length == 0 || key.Any(c => c <= 32 || c >= 127) ||
                    lines[i].Contains("\r") || lines[i].Contains("\n") ||
                    headers.ContainsKey(key) || key.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
                {
                    await SendResponseAsync(stream, 400, "Bad Request", "Invalid headers");
                    return;
                }
                headers.Add(key, lines[i].Substring(colon + 1).Trim(' ', '\t'));
            }

            int length = 0;
            if (headers.TryGetValue("Content-Length", out string value) &&
                (value.Length == 0 || value.Any(c => c < '0' || c > '9') ||
                 !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out length)))
            {
                await SendResponseAsync(stream, 400, "Bad Request", "Invalid content length");
                return;
            }

            if (method == "GET" && path == "/ping")
            {
                await SendResponseAsync(stream, 200, "OK", "abias-receiver-ok");
                return;
            }

            if (method != "POST" || path != "/api/upload")
            {
                await SendResponseAsync(stream, 404, "Not Found", "Unknown endpoint");
                return;
            }

            if (length <= 0 || received - sepIndex - 4 > length)
            {
                await SendResponseAsync(stream, 400, "Bad Request", "Invalid content length");
                return;
            }
            if (length > MaxUploadBytes)
            {
                await SendResponseAsync(stream, 413, "Payload Too Large", "Upload too large");
                return;
            }
            headers.TryGetValue("X-Pair-Code", out string clientCode);
            int status = CheckPairCode(ip, clientCode, out string authorizedCode);
            if (status != 200)
            {
                if (status == 429)
                    await SendResponseAsync(stream, 429, "Too Many Requests", "Try again later");
                else
                    await SendResponseAsync(stream, 401, "Unauthorized", "Invalid pair code");
                return;
            }

            headers.TryGetValue("X-File-Name", out string encodedName);
            string name = Uri.UnescapeDataString(encodedName ?? "");
            if (!PicoAdbSync.IsSafeCsvFileName(name))
            {
                await SendResponseAsync(stream, 400, "Bad Request", "Invalid CSV file name");
                return;
            }

            string destination = Path.GetFullPath(Path.Combine(directory, name));
            string temp = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                int offset = sepIndex + 4;
                int available = received - offset;
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true))
                {
                    await file.WriteAsync(buffer, offset, available, token);
                    while (available < length)
                    {
                        int count = await stream.ReadAsync(buffer, 0, Math.Min(buffer.Length, length - available), token);
                        if (count == 0)
                        {
                            await SendResponseAsync(stream, 400, "Bad Request", "Incomplete upload");
                            return;
                        }
                        await file.WriteAsync(buffer, 0, count, token);
                        available += count;
                    }
                }

                if (!TryCommitUpload(temp, destination, length, authorizedCode, token, out bool existed))
                {
                    await SendResponseAsync(stream, 409, "Conflict", "Snapshot or receiver settings changed");
                    return;
                }
                headers.TryGetValue("X-Device-Id", out string encodedDevice);
                string deviceId = Uri.UnescapeDataString(encodedDevice ?? "PICO");
                FileReceived?.Invoke(this, new WirelessReceivedEventArgs
                {
                    FullPath = destination, FileName = name, DeviceId = deviceId, WasUpdated = existed
                });
                await SendResponseAsync(stream, 200, "OK", "stored");
            }
            finally
            {
                try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        private bool TryCommitUpload(string temp, string destination, int length, string authorizedCode,
            CancellationToken token, out bool existed)
        {
            // Retire a gate after each commit. Waiters retry if another upload replaced the gate.
            while (true)
            {
                var gate = fileLocks.GetOrAdd(destination, _ => new object());
                lock (gate)
                {
                    if (!fileLocks.TryGetValue(destination, out var current) || current != gate) continue;
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        existed = File.Exists(destination);
                        if (requiredCode != authorizedCode || (existed && new FileInfo(destination).Length > length))
                            return false;
                        if (existed) File.Replace(temp, destination, null);
                        else File.Move(temp, destination);
                        return true;
                    }
                    finally { fileLocks.TryRemove(destination, out _); }
                }
            }
        }

        private static async Task SendResponseAsync(NetworkStream stream, int code, string reason, string bodyText)
        {
            byte[] body = Encoding.UTF8.GetBytes(bodyText ?? "");
            string header = $"HTTP/1.1 {code} {reason}\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";
            byte[] headerBytes = Encoding.ASCII.GetBytes(header);
            await stream.WriteAsync(headerBytes, 0, headerBytes.Length);
            await stream.WriteAsync(body, 0, body.Length);
        }

        private void EmitLog(string message) => LogMessage?.Invoke(this, message);
    }
}
