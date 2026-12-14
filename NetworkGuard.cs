using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;
using IOPath = System.IO.Path;

namespace ClaudeAccountSync
{
    sealed class NetworkGuardConfig
    {
        public bool Enabled = false;
        public bool AutoEnforceStartupGuard = false;
        public string ControllerUrl = "";
        public int ExpectedPort = 0; // 0 = follow active Clash mixed-port
        public string ExpectedProcess = ""; // empty = accept known Clash/Mihomo core process names
        public string GateGroupName = ""; // optional 2-stage kill-switch group (e.g. ClaudeGuard -> ManualGroup / REJECT)
        public string ManualGroupName = ""; // user's proxy selector group (e.g. Proxy / 节点选择 / 手动选择 / Claude)
        public string LockedNodeName = "";
        public string LockedExitIp = "";
        public bool StrictNodeLock = true;
        public bool StrictIpLock = true;
        public bool RequireRuleMode = true;
        public int MaxConsecutiveFlapFailures = 2;
        public int ProbeTimeoutMs = 4000;
        public int ProbeIntervalSeconds = 15;
        public int FastRecheckSeconds = 3;
        public bool AutoUnlockEnabled = true;
        public int AutoUnlockStableCount = 3;
        public int AutoUnlockProbeIntervalSeconds = 5;
        public string MihomoSecret = "";
        public List<string> ForbiddenNodes = DefaultForbiddenNodes();

        public static List<string> DefaultForbiddenNodes()
        {
            return new List<string>
            {
                "DIRECT",
                "REJECT",
                "REJECT-DROP",
                "自动选择",
                "Auto",
                "Fallback",
                "LoadBalance"
            };
        }

        public bool HasBaseline()
        {
            return !string.IsNullOrWhiteSpace(ManualGroupName) ||
                !string.IsNullOrWhiteSpace(LockedNodeName) ||
                !string.IsNullOrWhiteSpace(LockedExitIp);
        }

        public void Normalize()
        {
            ControllerUrl = (ControllerUrl ?? string.Empty).Trim().TrimEnd('/');
            if (!string.IsNullOrEmpty(ControllerUrl) && !MihomoApiClient.IsSafeLoopbackUrl(ControllerUrl))
                ControllerUrl = string.Empty;
            if (ExpectedPort < 0 || ExpectedPort > 65535) ExpectedPort = 0;
            ExpectedProcess = (ExpectedProcess ?? string.Empty).Trim();
            GateGroupName = (GateGroupName ?? string.Empty).Trim();
            ManualGroupName = (ManualGroupName ?? string.Empty).Trim();
            LockedNodeName = (LockedNodeName ?? string.Empty).Trim();
            LockedExitIp = (LockedExitIp ?? string.Empty).Trim();
            MihomoSecret = (MihomoSecret ?? string.Empty).Trim();
            if (MaxConsecutiveFlapFailures < 1) MaxConsecutiveFlapFailures = 1;
            if (MaxConsecutiveFlapFailures > 10) MaxConsecutiveFlapFailures = 10;
            if (ProbeTimeoutMs < 1000) ProbeTimeoutMs = 1000;
            if (ProbeTimeoutMs > 20000) ProbeTimeoutMs = 20000;
            if (ProbeIntervalSeconds < 5) ProbeIntervalSeconds = 5;
            if (FastRecheckSeconds < 2) FastRecheckSeconds = 2;
            if (AutoUnlockStableCount < 1) AutoUnlockStableCount = 1;
            if (AutoUnlockStableCount > 10) AutoUnlockStableCount = 10;
            if (AutoUnlockProbeIntervalSeconds < 1) AutoUnlockProbeIntervalSeconds = 1;
            if (AutoUnlockProbeIntervalSeconds > 120) AutoUnlockProbeIntervalSeconds = 120;
            if (ForbiddenNodes == null) ForbiddenNodes = DefaultForbiddenNodes();
            else
            {
                var cleaned = new List<string>();
                foreach (string item in ForbiddenNodes)
                {
                    string t = (item ?? string.Empty).Trim();
                    if (!string.IsNullOrEmpty(t) && !cleaned.Any(x => string.Equals(x, t, StringComparison.OrdinalIgnoreCase)))
                        cleaned.Add(t);
                }
                if (cleaned.Count == 0) cleaned = DefaultForbiddenNodes();
                ForbiddenNodes = cleaned;
            }
        }
    }

    sealed class NetworkGuardEvent
    {
        public string TimeUtc;
        public string Level;   // info, warn, lock, unlock
        public string Code;
        public string Message;
    }

    sealed class ClashProxyGroup
    {
        public string Name;
        public string Type;
        public string Now;
        public string[] All = new string[0];
    }

    sealed class NetworkGuardState
    {
        public bool Locked;
        public string LockReasonCode;
        public string LockReason;
        public string LockedAtUtc;
        public int ConsecutiveProbeFailures;
        public int ConsecutiveRecoverySuccesses;
        public string AutoUnlockStatus;
        public string LastObservedExitIp;
        public int LastLatencyMs = -1;
        public string LastProbeUtc;
        public string LastProbeError;
        public int EffectivePort;
        public string PortOwnerName;
        public int PortOwnerPid;
        public bool PortMismatch;
        public bool ClashReachable;
        public string ControllerEndpoint;
        public string ClashMode;
        public bool GateGroupPresent;
        public string GateCurrentTarget;
        public bool ManualGroupPresent;
        public string ManualCurrentNode;
        public bool ManualGroupHasReject;
        public int ActiveClaudeConnections;
        public int TotalKilledConnections;
        public bool HostsBlackholeActive;
        public string HostsSyncDetail;
        public bool EdgeDnsHardened;
        public bool FirefoxPolicyLocked;
        public bool HostsTaskReady;
        public bool CoworkServicePresent;
        public int CoworkServiceStartType = -1;
        public bool CoworkServiceDisabled = true;
        public bool ClaudeStartupLocked = true;
        public int ClaudeStartupState = -1;
        public bool StartupGuardNeedsElevation;
        public bool StartupGuardRisk;
        public string StartupGuardSummary;
        public string StartupGuardDetail;
        public string LastAuditUtc;
        public string PendingWarning;
        public List<NetworkGuardEvent> Events = new List<NetworkGuardEvent>();
    }

    sealed class ClashConnectionInfo
    {
        public string Id;
        public string Host;
        public string SniffHost;
        public string Process;
        public string ProcessPath;
        public string Network;
        public string DestinationPort;
        public string Rule;
        public string[] Chains = new string[0];
    }

    sealed class ClashSnapshot
    {
        public bool Reachable;
        public string Error;
        public string PipeName;
        public string ControllerEndpoint;
        public string Mode;
        public int MixedPort;
        public bool GateGroupPresent;
        public string GateCurrentTarget;
        public bool ManualGroupPresent;
        public string ManualCurrentNode;
        public bool ManualGroupHasReject;
        public List<ClashProxyGroup> SelectorGroups = new List<ClashProxyGroup>();
        public List<ClashConnectionInfo> Connections = new List<ClashConnectionInfo>();
    }

    sealed class PortOwnerSnapshot
    {
        public bool Listening;
        public int Port;
        public int Pid;
        public string ProcessName;
        public string ProcessPath;
        public bool MultipleOwners;
    }

    sealed class ExitProbeResult
    {
        public bool Ok;
        public string ExitIp;
        public int LatencyMs;
        public string Endpoint;
        public string Error;
    }

    sealed class HostsSyncResult
    {
        public bool Ok;
        public bool AppliedLock;
        public string Detail;
    }

    sealed class SystemHardeningSummary
    {
        public bool EdgeDnsHardened;
        public bool FirefoxPolicyLocked;
        public bool HostsTaskReady;
        public string Summary;
    }

    sealed class StartupGuardSnapshot
    {
        public bool CoworkServicePresent;
        public int CoworkServiceStartType = -1; // -1=not installed, 2=Auto, 3=Manual, 4=Disabled
        public bool CoworkServiceDisabled = true;
        public bool ClaudeStartupPresent;
        public int ClaudeStartupState = -1; // -1=none, 0=Disabled, 1=DisabledByUser, 2=Enabled, 3=DisabledByPolicy
        public bool ClaudeStartupLocked = true;
        public List<string> ExtraAutostartEntries = new List<string>();
        public List<string> AutoFixedItems = new List<string>();
        public bool NeedsElevation;
        public bool AllDisabled = true;
        public string Summary;
        public string Detail;
    }

    sealed class NetworkGuardActionResult
    {
        public bool Ok;
        public string Message;
        public NetworkGuardState State;
    }

    interface INetworkGuardPlatform
    {
        PortOwnerSnapshot CheckPortOwner(int port);
        ClashSnapshot ReadClashSnapshot(NetworkGuardConfig config);
        bool SetProxySelection(NetworkGuardConfig config, string groupName, string targetName, out string error);
        int CloseConnections(NetworkGuardConfig config, IEnumerable<string> connectionIds);
        ExitProbeResult ProbeExitIp(int proxyPort, int timeoutMs);
        HostsSyncResult SyncHostsBlackhole(bool locked, string stateDir);
        SystemHardeningSummary ReadSystemHardening(int effectivePort);
        StartupGuardSnapshot InspectAndEnforceStartupGuard(bool enforceUserLevel);
    }

    static class ClaudeTrafficMatcher
    {
        static readonly string[] ExactOrSuffixHosts = new[]
        {
            "anthropic.com",
            "claude.ai",
            "claude.com",
            "clau.de",
            "claudeusercontent.com",
            "claude.gg",
            "anthropic.org",
            "claude-ai.com",
            "servd-anthropic-website.b-cdn.net"
        };

        static readonly Regex ClaudePathRegex = new Regex(
            @"(?i)[\\/](?:WindowsApps[\\/](?:Claude|Anthropic\.Claude)_[^\\/]+|Claude-Data|AnthropicClaude)[\\/].*\.exe$",
            RegexOptions.Compiled);

        public static bool IsClaudeHost(string host)
        {
            if (string.IsNullOrWhiteSpace(host)) return false;
            string h = host.Trim().TrimEnd('.').ToLowerInvariant();
            if (h.IndexOf("anthropic", StringComparison.Ordinal) >= 0) return true;
            for (int i = 0; i < ExactOrSuffixHosts.Length; i++)
            {
                string suffix = ExactOrSuffixHosts[i];
                if (h == suffix || h.EndsWith("." + suffix, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        public static bool IsClaudeProcess(string processName, string processPath)
        {
            if (!string.IsNullOrWhiteSpace(processName))
            {
                string name = IOPath.GetFileName(processName.Trim());
                if (string.Equals(name, "Claude.exe", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, "claude", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            if (!string.IsNullOrWhiteSpace(processPath))
            {
                string trimmed = processPath.Trim();
                string file = IOPath.GetFileName(trimmed);
                if (string.Equals(file, "Claude.exe", StringComparison.OrdinalIgnoreCase)) return true;
                if (ClaudePathRegex.IsMatch(trimmed)) return true;
            }
            return false;
        }

        public static bool IsClaudeConnection(ClashConnectionInfo conn)
        {
            if (conn == null) return false;
            return IsClaudeHost(conn.Host) ||
                IsClaudeHost(conn.SniffHost) ||
                IsClaudeProcess(conn.Process, conn.ProcessPath);
        }

        public static bool IsBlockedChain(string[] chains)
        {
            if (chains == null || chains.Length == 0) return false;
            for (int i = 0; i < chains.Length; i++)
            {
                string c = (chains[i] ?? string.Empty).Trim();
                if (string.Equals(c, "REJECT", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(c, "REJECT-DROP", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        public static bool IsForbiddenNodeName(string nodeName, NetworkGuardConfig cfg = null)
        {
            if (string.IsNullOrWhiteSpace(nodeName)) return true;
            string t = nodeName.Trim();
            if (string.Equals(t, "DIRECT", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(t, "REJECT", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(t, "REJECT-DROP", StringComparison.OrdinalIgnoreCase))
                return true;

            List<string> list = cfg != null && cfg.ForbiddenNodes != null && cfg.ForbiddenNodes.Count > 0
                ? cfg.ForbiddenNodes
                : NetworkGuardConfig.DefaultForbiddenNodes();
            for (int i = 0; i < list.Count; i++)
            {
                string forbidden = (list[i] ?? string.Empty).Trim();
                if (!string.IsNullOrEmpty(forbidden) && string.Equals(t, forbidden, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        public static bool IsConnectionCompliant(ClashConnectionInfo conn, NetworkGuardConfig cfg)
        {
            if (conn == null || cfg == null) return true;
            if (!IsClaudeConnection(conn)) return true;
            if (IsBlockedChain(conn.Chains)) return true;
            if (conn.Chains == null || conn.Chains.Length == 0) return false;

            bool requireGate = !string.IsNullOrWhiteSpace(cfg.GateGroupName);
            bool requireManual = !string.IsNullOrWhiteSpace(cfg.ManualGroupName);
            bool requireNode = cfg.StrictNodeLock && !string.IsNullOrWhiteSpace(cfg.LockedNodeName);

            bool hasGate = !requireGate;
            bool hasManual = !requireManual;
            bool hasLockedNode = !requireNode;

            for (int i = 0; i < conn.Chains.Length; i++)
            {
                string hop = (conn.Chains[i] ?? string.Empty).Trim();
                if (IsForbiddenNodeName(hop, cfg)) return false;
                if (requireGate && string.Equals(hop, cfg.GateGroupName, StringComparison.Ordinal)) hasGate = true;
                if (requireManual && string.Equals(hop, cfg.ManualGroupName, StringComparison.Ordinal)) hasManual = true;
                if (requireNode && string.Equals(hop, cfg.LockedNodeName, StringComparison.Ordinal)) hasLockedNode = true;
            }
            return hasGate && hasManual && hasLockedNode;
        }
    }

    static class MihomoPipeHttp
    {
        public sealed class HttpResult
        {
            public int StatusCode;
            public string Body;
        }

        public static string FindPipeName()
        {
            try
            {
                string[] pipes = Directory.GetFiles(@"\\.\pipe\");
                string production = null;
                string verge = null;
                string mihomo = null;
                for (int i = 0; i < pipes.Length; i++)
                {
                    string name = pipes[i];
                    if (name.StartsWith(@"\\.\pipe\", StringComparison.OrdinalIgnoreCase))
                        name = name.Substring(9);
                    if (name.IndexOf("verge-mihomo-production-", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        production = name;
                        break;
                    }
                    if (verge == null && name.IndexOf("verge-mihomo", StringComparison.OrdinalIgnoreCase) >= 0)
                        verge = name;
                    if (mihomo == null &&
                        (name.IndexOf("clash-verge", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         name.IndexOf("mihomo", StringComparison.OrdinalIgnoreCase) >= 0))
                        mihomo = name;
                }
                return production ?? verge ?? mihomo;
            }
            catch
            {
                return null;
            }
        }

        public static HttpResult Request(string pipeName, string secret, string method, string path, string jsonBody, int timeoutMs)
        {
            if (string.IsNullOrEmpty(pipeName)) throw new IOException("未发现运行中的 Clash / Mihomo 本地控制管道。");
            byte[] bodyBytes = string.IsNullOrEmpty(jsonBody) ? new byte[0] : Encoding.UTF8.GetBytes(jsonBody);
            var sb = new StringBuilder();
            sb.Append(method).Append(' ').Append(path).Append(" HTTP/1.1\r\n");
            sb.Append("Host: localhost\r\n");
            if (!string.IsNullOrEmpty(secret)) sb.Append("Authorization: Bearer ").Append(secret).Append("\r\n");
            if (bodyBytes.Length > 0)
            {
                sb.Append("Content-Type: application/json\r\n");
                sb.Append("Content-Length: ").Append(bodyBytes.Length).Append("\r\n");
            }
            sb.Append("Connection: close\r\n\r\n");
            byte[] headerBytes = Encoding.ASCII.GetBytes(sb.ToString());

            using (var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut))
            {
                pipe.Connect(timeoutMs);
                pipe.Write(headerBytes, 0, headerBytes.Length);
                if (bodyBytes.Length > 0) pipe.Write(bodyBytes, 0, bodyBytes.Length);
                pipe.Flush();

                using (var ms = new MemoryStream())
                {
                    byte[] buffer = new byte[8192];
                    int read;
                    while ((read = pipe.Read(buffer, 0, buffer.Length)) > 0)
                        ms.Write(buffer, 0, read);
                    return ParseHttpResponse(ms.ToArray());
                }
            }
        }

        internal static HttpResult ParseHttpResponse(byte[] raw)
        {
            if (raw == null || raw.Length == 0) throw new IOException("Mihomo 控制管道返回空响应。");
            int split = FindHeaderEnd(raw);
            if (split < 0) throw new IOException("Mihomo 控制管道返回无效 HTTP 响应。");
            string headerText = Encoding.ASCII.GetString(raw, 0, split);
            string[] lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None);
            int statusCode = 0;
            if (lines.Length > 0)
            {
                string[] parts = lines[0].Split(' ');
                if (parts.Length >= 2) int.TryParse(parts[1], out statusCode);
            }
            bool chunked = false;
            for (int i = 1; i < lines.Length; i++)
            {
                if (lines[i].StartsWith("Transfer-Encoding:", StringComparison.OrdinalIgnoreCase) &&
                    lines[i].IndexOf("chunked", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    chunked = true;
                    break;
                }
            }
            int bodyOffset = split + 4;
            int bodyLength = Math.Max(0, raw.Length - bodyOffset);
            byte[] bodyBytes;
            if (chunked)
                bodyBytes = DecodeChunked(raw, bodyOffset, bodyLength);
            else
            {
                bodyBytes = new byte[bodyLength];
                Buffer.BlockCopy(raw, bodyOffset, bodyBytes, 0, bodyLength);
            }
            return new HttpResult
            {
                StatusCode = statusCode,
                Body = Encoding.UTF8.GetString(bodyBytes)
            };
        }

        static int FindHeaderEnd(byte[] raw)
        {
            for (int i = 0; i <= raw.Length - 4; i++)
                if (raw[i] == 13 && raw[i + 1] == 10 && raw[i + 2] == 13 && raw[i + 3] == 10)
                    return i;
            return -1;
        }

        internal static byte[] DecodeChunked(byte[] raw, int offset, int length)
        {
            int pos = offset;
            int end = offset + length;
            using (var output = new MemoryStream())
            {
                while (pos < end)
                {
                    int lineEnd = -1;
                    for (int i = pos; i <= end - 2; i++)
                    {
                        if (raw[i] == 13 && raw[i + 1] == 10) { lineEnd = i; break; }
                    }
                    if (lineEnd < 0) break;
                    string sizeLine = Encoding.ASCII.GetString(raw, pos, lineEnd - pos).Trim();
                    int semi = sizeLine.IndexOf(';');
                    if (semi >= 0) sizeLine = sizeLine.Substring(0, semi).Trim();
                    int chunkSize;
                    if (!int.TryParse(sizeLine, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out chunkSize) || chunkSize < 0)
                        break;
                    pos = lineEnd + 2;
                    if (chunkSize == 0) break;
                    int take = Math.Min(chunkSize, end - pos);
                    if (take > 0) output.Write(raw, pos, take);
                    pos += take;
                    if (pos + 2 <= end && raw[pos] == 13 && raw[pos + 1] == 10) pos += 2;
                }
                return output.ToArray();
            }
        }
    }

    static class MihomoApiClient
    {
        static readonly string[] CommonLoopbackControllers = new[]
        {
            "http://127.0.0.1:9097",
            "http://127.0.0.1:9090"
        };

        internal sealed class Endpoint
        {
            public string PipeName;
            public string HttpBaseUrl;
            public string Display { get { return !string.IsNullOrEmpty(HttpBaseUrl) ? HttpBaseUrl : (!string.IsNullOrEmpty(PipeName) ? @"\\.\pipe\" + PipeName : string.Empty); } }
        }

        public static bool IsSafeLoopbackUrl(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            Uri uri;
            if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out uri)) return false;
            if (!string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase)) return false;
            if (!string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment)) return false;
            if (uri.Port < 1 || uri.Port > 65535) return false;
            string host = uri.Host;
            return string.Equals(host, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(host, "::1", StringComparison.OrdinalIgnoreCase);
        }

        public static Endpoint ResolveEndpoint(NetworkGuardConfig config, out string error)
        {
            error = null;
            string configured = config != null ? (config.ControllerUrl ?? string.Empty).Trim().TrimEnd('/') : string.Empty;
            if (!string.IsNullOrEmpty(configured))
            {
                if (!IsSafeLoopbackUrl(configured))
                {
                    error = "控制接口仅允许本机回环地址（如 http://127.0.0.1:9090）。";
                    return null;
                }
                return new Endpoint { HttpBaseUrl = configured };
            }

            string pipe = MihomoPipeHttp.FindPipeName();
            if (!string.IsNullOrEmpty(pipe))
                return new Endpoint { PipeName = pipe };

            string secret = config != null ? config.MihomoSecret : string.Empty;
            for (int i = 0; i < CommonLoopbackControllers.Length; i++)
            {
                string url = CommonLoopbackControllers[i];
                try
                {
                    MihomoPipeHttp.HttpResult probe = HttpRequest(url, secret, "GET", "/configs", null, 450);
                    if (probe.StatusCode == 200 || probe.StatusCode == 401)
                        return new Endpoint { HttpBaseUrl = url };
                }
                catch { }
            }

            error = "未检测到运行中的 Clash / Mihomo 控制管道或本地控制端口（可在设置中手动填入外部控制地址）。";
            return null;
        }

        public static MihomoPipeHttp.HttpResult Request(Endpoint endpoint, string secret, string method, string path, string jsonBody, int timeoutMs)
        {
            if (endpoint == null) throw new IOException("未指定 Clash / Mihomo 控制接口。");
            if (!string.IsNullOrEmpty(endpoint.HttpBaseUrl))
                return HttpRequest(endpoint.HttpBaseUrl, secret, method, path, jsonBody, timeoutMs);
            return MihomoPipeHttp.Request(endpoint.PipeName, secret, method, path, jsonBody, timeoutMs);
        }

        static MihomoPipeHttp.HttpResult HttpRequest(string baseUrl, string secret, string method, string path, string jsonBody, int timeoutMs)
        {
            if (!IsSafeLoopbackUrl(baseUrl)) throw new IOException("拒绝访问非本机回环的控制接口地址。");
            var req = (HttpWebRequest)WebRequest.Create(baseUrl.TrimEnd('/') + path);
            req.Method = method;
            req.Proxy = null; // Always talk directly to loopback controller.
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.KeepAlive = false;
            req.AllowAutoRedirect = false;
            if (!string.IsNullOrEmpty(secret))
                req.Headers["Authorization"] = "Bearer " + secret;
            if (!string.IsNullOrEmpty(jsonBody))
            {
                byte[] bytes = Encoding.UTF8.GetBytes(jsonBody);
                req.ContentType = "application/json";
                req.ContentLength = bytes.Length;
                using (Stream reqStream = req.GetRequestStream())
                    reqStream.Write(bytes, 0, bytes.Length);
            }
            try
            {
                using (var resp = (HttpWebResponse)req.GetResponse())
                    return ReadHttpWebResponse(resp);
            }
            catch (WebException wex)
            {
                var errResp = wex.Response as HttpWebResponse;
                if (errResp != null)
                {
                    using (errResp) return ReadHttpWebResponse(errResp);
                }
                throw;
            }
        }

        static MihomoPipeHttp.HttpResult ReadHttpWebResponse(HttpWebResponse resp)
        {
            string body = string.Empty;
            using (Stream stream = resp.GetResponseStream())
            {
                if (stream != null)
                {
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                        body = reader.ReadToEnd();
                }
            }
            return new MihomoPipeHttp.HttpResult { StatusCode = (int)resp.StatusCode, Body = body };
        }
    }

    sealed class WindowsNetworkGuardPlatform : INetworkGuardPlatform
    {
        static readonly string[] ProbeUrls = new[]
        {
            "https://api.ipify.org",
            "https://ipv4.icanhazip.com",
            "https://ifconfig.me/ip"
        };

        static WindowsNetworkGuardPlatform()
        {
            try
            {
                // .NET Framework 4.x explicit TLS 1.2 opt-in (3072).
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | SecurityProtocolType.Tls;
            }
            catch { }
        }

        [DllImport("iphlpapi.dll", SetLastError = true)]
        static extern uint GetExtendedTcpTable(IntPtr pTcpTable, ref int dwOutBufLen, bool sort, int ipVersion, int tblClass, uint reserved);

        const int AF_INET = 2;
        const int AF_INET6 = 23;
        const int TCP_TABLE_OWNER_PID_LISTENER = 3;

        void CollectPortPids(int ipVersion, int rowSize, int portOffset, int pidOffset, int port, HashSet<int> pids)
        {
            try
            {
                int size = 0;
                GetExtendedTcpTable(IntPtr.Zero, ref size, false, ipVersion, TCP_TABLE_OWNER_PID_LISTENER, 0);
                if (size <= 0) return;
                IntPtr buffer = Marshal.AllocHGlobal(size);
                try
                {
                    if (GetExtendedTcpTable(buffer, ref size, false, ipVersion, TCP_TABLE_OWNER_PID_LISTENER, 0) == 0)
                    {
                        int count = Marshal.ReadInt32(buffer);
                        IntPtr rowPtr = IntPtr.Add(buffer, 4);
                        for (int i = 0; i < count; i++)
                        {
                            int rawPort = Marshal.ReadInt32(rowPtr, portOffset);
                            int localPort = ((rawPort & 0xFF) << 8) | ((rawPort >> 8) & 0xFF);
                            if (localPort == port)
                            {
                                int pid = Marshal.ReadInt32(rowPtr, pidOffset);
                                if (pid > 0) pids.Add(pid);
                            }
                            rowPtr = IntPtr.Add(rowPtr, rowSize);
                        }
                    }
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            catch { }
        }

        public PortOwnerSnapshot CheckPortOwner(int port)
        {
            var result = new PortOwnerSnapshot { Port = port };
            if (port < 1 || port > 65535) return result;
            var pids = new HashSet<int>();
            // MIB_TCPROW_OWNER_PID (24B): localPort@8, pid@20
            CollectPortPids(AF_INET, 24, 8, 20, port, pids);
            // MIB_TCP6ROW_OWNER_PID (56B): localAddr(16B) + scopeId(4B) + localPort@20 + ... + pid@52
            CollectPortPids(AF_INET6, 56, 20, 52, port, pids);

            if (pids.Count == 0) return result;
            result.Listening = true;
            result.MultipleOwners = pids.Count > 1;
            int ownerPid = pids.First();
            result.Pid = ownerPid;
            try
            {
                using (Process p = Process.GetProcessById(ownerPid))
                {
                    result.ProcessName = p.ProcessName;
                    try { result.ProcessPath = p.MainModule != null ? p.MainModule.FileName : null; }
                    catch { }
                }
            }
            catch { }
            return result;
        }

        public ClashSnapshot ReadClashSnapshot(NetworkGuardConfig config)
        {
            var snap = new ClashSnapshot();
            string resolveErr;
            MihomoApiClient.Endpoint ep = MihomoApiClient.ResolveEndpoint(config, out resolveErr);
            if (ep == null)
            {
                snap.Error = resolveErr;
                return snap;
            }
            snap.PipeName = ep.PipeName;
            snap.ControllerEndpoint = ep.Display;
            try
            {
                var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                MihomoPipeHttp.HttpResult cfgResp = MihomoApiClient.Request(ep, config.MihomoSecret, "GET", "/configs", null, 2500);
                if (cfgResp.StatusCode == 401)
                {
                    snap.Error = "Clash 控制接口鉴权失败（HTTP 401），请在「配置节点与规则」中填写正确的 API Secret。";
                    return snap;
                }
                if (cfgResp.StatusCode != 200)
                {
                    snap.Error = "读取 Clash 配置失败（HTTP " + cfgResp.StatusCode + "）。";
                    return snap;
                }
                var cfgObj = json.Deserialize<Dictionary<string, object>>(cfgResp.Body);
                snap.Mode = Str(cfgObj, "mode");
                snap.MixedPort = Int(cfgObj, "mixed-port");
                if (snap.MixedPort <= 0) snap.MixedPort = Int(cfgObj, "port");

                MihomoPipeHttp.HttpResult proxyResp = MihomoApiClient.Request(ep, config.MihomoSecret, "GET", "/proxies", null, 2500);
                if (proxyResp.StatusCode == 200)
                {
                    var root = json.Deserialize<Dictionary<string, object>>(proxyResp.Body);
                    var proxies = Dict(root, "proxies");
                    if (proxies != null)
                    {
                        foreach (KeyValuePair<string, object> kv in proxies)
                        {
                            var gMap = kv.Value as Dictionary<string, object>;
                            if (gMap == null) continue;
                            string type = Str(gMap, "type");
                            if (!string.Equals(type, "Selector", StringComparison.OrdinalIgnoreCase)) continue;
                            if (string.Equals(kv.Key, "GLOBAL", StringComparison.OrdinalIgnoreCase)) continue;
                            snap.SelectorGroups.Add(new ClashProxyGroup
                            {
                                Name = kv.Key,
                                Type = type,
                                Now = Str(gMap, "now"),
                                All = StrArray(gMap, "all")
                            });
                        }
                        snap.SelectorGroups.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

                        if (!string.IsNullOrWhiteSpace(config.GateGroupName))
                        {
                            var gate = Dict(proxies, config.GateGroupName);
                            if (gate != null)
                            {
                                snap.GateGroupPresent = true;
                                snap.GateCurrentTarget = Str(gate, "now");
                            }
                        }
                        if (!string.IsNullOrWhiteSpace(config.ManualGroupName))
                        {
                            var manual = Dict(proxies, config.ManualGroupName);
                            if (manual != null)
                            {
                                snap.ManualGroupPresent = true;
                                snap.ManualCurrentNode = Str(manual, "now");
                                string[] all = StrArray(manual, "all");
                                snap.ManualGroupHasReject = all.Any(n => string.Equals(n, "REJECT", StringComparison.OrdinalIgnoreCase));
                            }
                        }
                    }
                }

                MihomoPipeHttp.HttpResult connResp = MihomoApiClient.Request(ep, config.MihomoSecret, "GET", "/connections", null, 2500);
                if (connResp.StatusCode == 200)
                {
                    var root = json.Deserialize<Dictionary<string, object>>(connResp.Body);
                    var list = root != null && root.ContainsKey("connections") ? root["connections"] as IEnumerable : null;
                    if (list != null)
                    {
                        foreach (object item in list)
                        {
                            var map = item as Dictionary<string, object>;
                            if (map == null) continue;
                            var meta = Dict(map, "metadata");
                            var info = new ClashConnectionInfo
                            {
                                Id = Str(map, "id"),
                                Rule = Str(map, "rule"),
                                Host = Str(meta, "host"),
                                SniffHost = Str(meta, "sniffHost"),
                                Process = Str(meta, "process"),
                                ProcessPath = Str(meta, "processPath"),
                                Network = Str(meta, "network"),
                                DestinationPort = Str(meta, "destinationPort"),
                                Chains = StrArray(map, "chains")
                            };
                            snap.Connections.Add(info);
                        }
                    }
                }

                snap.Reachable = true;
                return snap;
            }
            catch (Exception ex)
            {
                snap.Error = ex.Message;
                return snap;
            }
        }

        public bool SetProxySelection(NetworkGuardConfig config, string groupName, string targetName, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(groupName) || string.IsNullOrWhiteSpace(targetName))
            {
                error = "代理组或目标节点为空。";
                return false;
            }
            string resolveErr;
            MihomoApiClient.Endpoint ep = MihomoApiClient.ResolveEndpoint(config, out resolveErr);
            if (ep == null)
            {
                error = resolveErr;
                return false;
            }
            try
            {
                var json = new JavaScriptSerializer();
                string payload = json.Serialize(new Dictionary<string, object> { { "name", targetName } });
                string path = "/proxies/" + Uri.EscapeDataString(groupName);
                MihomoPipeHttp.HttpResult resp = MihomoApiClient.Request(ep, config.MihomoSecret, "PUT", path, payload, 2500);
                if (resp.StatusCode == 200 || resp.StatusCode == 204) return true;
                error = "切换代理组失败（HTTP " + resp.StatusCode + "）：" + resp.Body;
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public int CloseConnections(NetworkGuardConfig config, IEnumerable<string> connectionIds)
        {
            string resolveErr;
            MihomoApiClient.Endpoint ep = MihomoApiClient.ResolveEndpoint(config, out resolveErr);
            if (ep == null || connectionIds == null) return 0;
            int closed = 0;
            foreach (string id in connectionIds)
            {
                if (string.IsNullOrWhiteSpace(id)) continue;
                try
                {
                    MihomoPipeHttp.HttpResult resp = MihomoApiClient.Request(ep, config.MihomoSecret, "DELETE", "/connections/" + Uri.EscapeDataString(id), null, 1500);
                    if (resp.StatusCode == 200 || resp.StatusCode == 204) closed++;
                }
                catch { }
            }
            return closed;
        }

        public ExitProbeResult ProbeExitIp(int proxyPort, int timeoutMs)
        {
            if (proxyPort < 1 || proxyPort > 65535)
                return new ExitProbeResult { Ok = false, Error = "代理端口无效。" };

            var errors = new List<string>();
            for (int i = 0; i < ProbeUrls.Length; i++)
            {
                string url = ProbeUrls[i];
                var sw = Stopwatch.StartNew();
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create(url);
                    req.Method = "GET";
                    req.Proxy = new WebProxy("http://127.0.0.1:" + proxyPort, false);
                    req.Timeout = timeoutMs;
                    req.ReadWriteTimeout = timeoutMs;
                    req.KeepAlive = false;
                    req.AllowAutoRedirect = false;
                    req.UserAgent = "claude-switch-NetworkGuard/1.2";
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    using (var stream = resp.GetResponseStream())
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        string text = (reader.ReadToEnd() ?? string.Empty).Trim();
                        sw.Stop();
                        IPAddress parsed;
                        if (IPAddress.TryParse(text, out parsed))
                        {
                            return new ExitProbeResult
                            {
                                Ok = true,
                                ExitIp = parsed.ToString(),
                                LatencyMs = (int)sw.ElapsedMilliseconds,
                                Endpoint = url
                            };
                        }
                        errors.Add(url + ": 非法 IP 返回");
                    }
                }
                catch (Exception ex)
                {
                    errors.Add(url + ": " + ex.Message);
                }
            }
            return new ExitProbeResult
            {
                Ok = false,
                Error = string.Join("；", errors.Take(2).ToArray())
            };
        }

        public HostsSyncResult SyncHostsBlackhole(bool locked, string stateDir)
        {
            string mode = locked ? "LOCK" : "UNLOCK";
            try
            {
                string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                bool helperExists = File.Exists(IOPath.Combine(pf, @"ClaudeClashGuard\HostsLockHelper.exe"));
                if (!helperExists)
                {
                    return new HostsSyncResult
                    {
                        Ok = false,
                        AppliedLock = false,
                        Detail = "未配置可选的系统 hosts 黑洞任务（当前仅通过 Clash 策略与连接切断执行拦截）。"
                    };
                }

                Directory.CreateDirectory(stateDir);
                string stateFile = IOPath.Combine(stateDir, "network-guard-hosts.state");
                string ackFile = IOPath.Combine(stateDir, "network-guard-hosts.applied");
                File.WriteAllText(stateFile, mode, new UTF8Encoding(false));

                var psi = new ProcessStartInfo("schtasks.exe", "/Run /TN \"\\ClaudeClashGuard\\SyncHostsLock\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using (Process p = Process.Start(psi))
                {
                    if (p != null)
                    {
                        p.WaitForExit(3000);
                        if (p.ExitCode != 0)
                        {
                            return new HostsSyncResult
                            {
                                Ok = false,
                                AppliedLock = false,
                                Detail = "可选 hosts 黑洞计划任务未就绪（Clash 策略与连接切断仍正常生效）。"
                            };
                        }
                    }
                }

                for (int i = 0; i < 15; i++)
                {
                    if (File.Exists(ackFile))
                    {
                        string ack = File.ReadAllText(ackFile, Encoding.UTF8).Trim();
                        if (ack.StartsWith(mode + "|", StringComparison.Ordinal))
                        {
                            return new HostsSyncResult
                            {
                                Ok = true,
                                AppliedLock = locked,
                                Detail = locked ? "系统 hosts 黑洞已启用并刷新 DNS" : "系统 hosts 黑洞已解除并刷新 DNS"
                            };
                        }
                    }
                    Thread.Sleep(100);
                }
                return new HostsSyncResult
                {
                    Ok = true,
                    AppliedLock = locked,
                    Detail = locked ? "已触发 hosts 黑洞任务" : "已触发 hosts 解锁任务"
                };
            }
            catch (Exception ex)
            {
                return new HostsSyncResult { Ok = false, AppliedLock = false, Detail = "hosts 黑洞触发异常：" + ex.Message };
            }
        }

        public SystemHardeningSummary ReadSystemHardening(int effectivePort)
        {
            var summary = new SystemHardeningSummary();
            try
            {
                string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                string installLog = IOPath.Combine(pf, @"ClaudeClashGuard\install-result.txt");
                if (File.Exists(installLog))
                {
                    string text = File.ReadAllText(installLog, Encoding.UTF8);
                    summary.HostsTaskReady = File.Exists(IOPath.Combine(pf, @"ClaudeClashGuard\HostsLockHelper.exe")) &&
                        text.IndexOf("SyncHostsLock", StringComparison.Ordinal) >= 0;
                }
                string ffPolicy = IOPath.Combine(pf, @"Mozilla Firefox\distribution\policies.json");
                if (effectivePort > 0 && File.Exists(ffPolicy))
                {
                    string txt = File.ReadAllText(ffPolicy, Encoding.UTF8);
                    summary.FirefoxPolicyLocked = txt.IndexOf("127.0.0.1:" + effectivePort, StringComparison.Ordinal) >= 0;
                }
                using (RegistryKey edge = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Edge"))
                {
                    if (edge != null)
                    {
                        string doh = edge.GetValue("DnsOverHttpsMode") as string;
                        object builtIn = edge.GetValue("BuiltInDnsClientEnabled");
                        summary.EdgeDnsHardened = string.Equals(doh, "off", StringComparison.OrdinalIgnoreCase) && Equals(builtIn, 0);
                    }
                }
            }
            catch { }
            summary.Summary = (summary.EdgeDnsHardened ? "Edge DoH 已禁" : "Edge DoH 默认") + " · " +
                (summary.FirefoxPolicyLocked ? "Firefox 代理策略已对齐" : "Firefox 未设固定策略");
            return summary;
        }

        static readonly Regex StartupTargetRegex = new Regex(@"(?i)(?:claude|cowork|anthropic)", RegexOptions.Compiled);
        static readonly Regex StartupSelfIgnoreRegex = new Regex(@"(?i)(?:ClaudeAccountSync|claude-switch|ClaudeClashGuard)", RegexOptions.Compiled);

        internal static bool IsForeignClaudeStartupEntry(string name, string value)
        {
            string combined = (name ?? string.Empty) + " " + (value ?? string.Empty);
            if (string.IsNullOrWhiteSpace(combined)) return false;
            if (StartupSelfIgnoreRegex.IsMatch(combined)) return false;
            return StartupTargetRegex.IsMatch(combined);
        }

        public StartupGuardSnapshot InspectAndEnforceStartupGuard(bool enforceUserLevel)
        {
            var snap = new StartupGuardSnapshot();
            var details = new List<string>();

            // 1. Check CoworkVMService (HKLM\SYSTEM\CurrentControlSet\Services\CoworkVMService)
            try
            {
                using (RegistryKey svcKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\CoworkVMService", false))
                {
                    if (svcKey != null)
                    {
                        snap.CoworkServicePresent = true;
                        object startObj = svcKey.GetValue("Start");
                        int startType = startObj != null ? Convert.ToInt32(startObj, CultureInfo.InvariantCulture) : -1;
                        snap.CoworkServiceStartType = startType;
                        snap.CoworkServiceDisabled = (startType == 4);
                        if (!snap.CoworkServiceDisabled)
                        {
                            snap.NeedsElevation = true;
                            details.Add("CoworkVMService 服务未禁用（当前 Start=" + FormatServiceStartType(startType) + "，存在开机自启/后台拉起风险）");
                        }
                        else
                        {
                            details.Add("CoworkVMService 服务：已禁用 (DISABLED)");
                        }
                    }
                    else
                    {
                        snap.CoworkServicePresent = false;
                        snap.CoworkServiceStartType = -1;
                        snap.CoworkServiceDisabled = true;
                        details.Add("CoworkVMService 服务：未安装");
                    }
                }
            }
            catch (Exception ex)
            {
                details.Add("CoworkVMService 检查异常：" + ex.Message);
            }

            // 2. Check MSIX ClaudeStartup task under HKCU AppModel\SystemAppData\Claude_*\ClaudeStartup
            try
            {
                const string appDataRoot = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";
                using (RegistryKey root = Registry.CurrentUser.OpenSubKey(appDataRoot, false))
                {
                    if (root != null)
                    {
                        bool anyUnlocked = false;
                        foreach (string pkgName in root.GetSubKeyNames())
                        {
                            if (!IsForeignClaudeStartupEntry(pkgName, null)) continue;
                            string subPath = appDataRoot + "\\" + pkgName + "\\ClaudeStartup";
                            using (RegistryKey stKey = Registry.CurrentUser.OpenSubKey(subPath, false))
                            {
                                if (stKey == null) continue;
                                snap.ClaudeStartupPresent = true;
                                object stateObj = stKey.GetValue("State");
                                int stVal = stateObj != null ? Convert.ToInt32(stateObj, CultureInfo.InvariantCulture) : 0;
                                snap.ClaudeStartupState = stVal;
                                if (stVal != 1 && stVal != 3)
                                {
                                    if (enforceUserLevel)
                                    {
                                        try
                                        {
                                            using (RegistryKey wKey = Registry.CurrentUser.OpenSubKey(subPath, true))
                                            {
                                                if (wKey != null)
                                                {
                                                    wKey.SetValue("State", 1, RegistryValueKind.DWord);
                                                    snap.ClaudeStartupState = 1;
                                                    snap.AutoFixedItems.Add("MSIX ClaudeStartup（原 State=" + stVal + " → 已锁死为 1/DisabledByUser）");
                                                    continue;
                                                }
                                            }
                                        }
                                        catch { }
                                    }
                                    anyUnlocked = true;
                                }
                            }
                        }
                        snap.ClaudeStartupLocked = !anyUnlocked;
                        if (snap.ClaudeStartupPresent)
                        {
                            details.Add(snap.ClaudeStartupLocked
                                ? "MSIX ClaudeStartup：已锁死禁用 (State=" + snap.ClaudeStartupState + ")"
                                : "MSIX ClaudeStartup：未锁死 (State=" + snap.ClaudeStartupState + ")");
                        }
                        else
                        {
                            details.Add("MSIX ClaudeStartup：未发现自启任务");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                details.Add("MSIX ClaudeStartup 检查异常：" + ex.Message);
            }

            // 3. Check Registry Run keys (HKCU auto-remediated only when enabled, HKLM flagged for elevation)
            InspectRunKey(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run", "HKCU\\Run", enforceUserLevel, snap);
            InspectRunKey(Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Run", "HKLM\\Run", false, snap);
            InspectRunKey(Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "HKLM\\WOW6432Node\\Run", false, snap);

            // 4. Check Startup folders
            InspectStartupFolder(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "用户启动目录", enforceUserLevel, snap);
            InspectStartupFolder(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), "公共启动目录", false, snap);

            if (snap.ExtraAutostartEntries.Count > 0)
                details.Add("发现额外自启项：" + string.Join("；", snap.ExtraAutostartEntries.ToArray()));
            if (snap.AutoFixedItems.Count > 0)
                details.Add("本次已自动压制：" + string.Join("；", snap.AutoFixedItems.ToArray()));

            snap.AllDisabled = snap.CoworkServiceDisabled && snap.ClaudeStartupLocked && snap.ExtraAutostartEntries.Count == 0;
            if (snap.AllDisabled)
            {
                snap.Summary = (snap.CoworkServicePresent ? "CoworkVMService 已禁用" : "Cowork 服务未安装") +
                    " · " + (snap.ClaudeStartupPresent ? "ClaudeStartup 已锁死" : "无 Claude 自启项");
            }
            else
            {
                var risks = new List<string>();
                if (!snap.CoworkServiceDisabled)
                    risks.Add("CoworkVMService=" + FormatServiceStartType(snap.CoworkServiceStartType));
                if (!snap.ClaudeStartupLocked)
                    risks.Add("ClaudeStartup 未锁死(State=" + snap.ClaudeStartupState + ")");
                if (snap.ExtraAutostartEntries.Count > 0)
                    risks.Add(snap.ExtraAutostartEntries.Count + " 项额外自启");
                snap.Summary = "检测到自启风险：" + string.Join(" · ", risks.ToArray());
            }
            snap.Detail = string.Join("\r\n", details.ToArray());
            return snap;
        }

        static void InspectRunKey(RegistryKey hive, string subKeyPath, string label, bool autoRemove, StartupGuardSnapshot snap)
        {
            try
            {
                using (RegistryKey key = hive.OpenSubKey(subKeyPath, autoRemove))
                {
                    if (key == null) return;
                    foreach (string valName in key.GetValueNames())
                    {
                        object valObj = key.GetValue(valName);
                        string valStr = valObj != null ? valObj.ToString() : string.Empty;
                        if (!IsForeignClaudeStartupEntry(valName, valStr)) continue;
                        if (autoRemove)
                        {
                            try
                            {
                                key.DeleteValue(valName, false);
                                snap.AutoFixedItems.Add(label + "\\" + valName);
                                continue;
                            }
                            catch { }
                        }
                        snap.ExtraAutostartEntries.Add(label + "\\" + valName);
                        if (hive == Registry.LocalMachine) snap.NeedsElevation = true;
                    }
                }
            }
            catch { }
        }

        static void InspectStartupFolder(string folder, string label, bool autoRemove, StartupGuardSnapshot snap)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return;
                foreach (string file in Directory.GetFiles(folder))
                {
                    string name = IOPath.GetFileName(file);
                    if (!IsForeignClaudeStartupEntry(name, file)) continue;
                    if (autoRemove)
                    {
                        try
                        {
                            File.Delete(file);
                            snap.AutoFixedItems.Add(label + "\\" + name);
                            continue;
                        }
                        catch { }
                    }
                    snap.ExtraAutostartEntries.Add(label + "\\" + name);
                    if (!autoRemove) snap.NeedsElevation = true;
                }
            }
            catch { }
        }

        public static string FormatServiceStartType(int startType)
        {
            switch (startType)
            {
                case 0: return "BOOT(0)";
                case 1: return "SYSTEM(1)";
                case 2: return "AUTO_START(2)";
                case 3: return "DEMAND(3)";
                case 4: return "DISABLED(4)";
                default: return startType < 0 ? "未安装" : startType.ToString(CultureInfo.InvariantCulture);
            }
        }

        public static string BuildElevatedDisableStartupCommand()
        {
            return
                "$ErrorActionPreference='SilentlyContinue';" +
                "sc.exe stop CoworkVMService | Out-Null;" +
                "if (Test-Path 'HKLM:\\SYSTEM\\CurrentControlSet\\Services\\CoworkVMService') { Set-ItemProperty -Path 'HKLM:\\SYSTEM\\CurrentControlSet\\Services\\CoworkVMService' -Name 'Start' -Value 4 -Type DWord };" +
                "foreach ($p in @('HKLM:\\Software\\Microsoft\\Windows\\CurrentVersion\\Run','HKLM:\\Software\\WOW6432Node\\Microsoft\\Windows\\CurrentVersion\\Run')) {" +
                "  if (Test-Path $p) {" +
                "    $props = Get-ItemProperty $p;" +
                "    foreach ($pr in $props.PSObject.Properties) {" +
                "      if ($pr.Name -like 'PS*') { continue };" +
                "      $combo = \"$($pr.Name) $($pr.Value)\";" +
                "      if ($combo -match '(?i)claude|cowork|anthropic' -and $combo -notmatch '(?i)ClaudeAccountSync|claude-switch|ClaudeClashGuard') { Remove-ItemProperty -Path $p -Name $pr.Name -Force }" +
                "    }" +
                "  }" +
                "};" +
                "$common = [Environment]::GetFolderPath('CommonStartup');" +
                "if ($common -and (Test-Path $common)) { Get-ChildItem $common -File | Where-Object { $_.Name -match '(?i)claude|cowork|anthropic' -and $_.Name -notmatch '(?i)ClaudeAccountSync|claude-switch|ClaudeClashGuard' } | Remove-Item -Force }";
        }

        static Dictionary<string, object> Dict(Dictionary<string, object> map, string key)
        {
            object v;
            return map != null && map.TryGetValue(key, out v) ? v as Dictionary<string, object> : null;
        }

        static string Str(Dictionary<string, object> map, string key)
        {
            object v;
            return map != null && map.TryGetValue(key, out v) && v != null ? v.ToString() : null;
        }

        static int Int(Dictionary<string, object> map, string key)
        {
            object v;
            if (map == null || !map.TryGetValue(key, out v) || v == null) return 0;
            int n;
            return int.TryParse(v.ToString(), out n) ? n : 0;
        }

        static string[] StrArray(Dictionary<string, object> map, string key)
        {
            object v;
            if (map == null || !map.TryGetValue(key, out v) || v == null) return new string[0];
            var list = v as IEnumerable;
            if (list == null || v is string) return new string[0];
            var outList = new List<string>();
            foreach (object item in list)
                if (item != null) outList.Add(item.ToString());
            return outList.ToArray();
        }
    }

    sealed class NetworkGuardService
    {
        const int MaxEvents = 80;
        readonly object gate = new object();
        readonly object mutationGate = new object();
        readonly object evalGate = new object();
        readonly string stateDir;
        readonly string configPath;
        readonly string statePath;
        readonly Action<string> logSink;
        readonly INetworkGuardPlatform platform;
        readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        NetworkGuardConfig config;
        NetworkGuardState state;
        DateTime lastProbeAttemptUtc = DateTime.MinValue;
        DateTime lastRecoveryProbeUtc = DateTime.MinValue;
        DateTime lastRecoverySuccessUtc = DateTime.MinValue;
        DateTime lastStartupAuditUtc = DateTime.MinValue;
        long stateVersion;
        bool alertPendingForCurrentLock;
        bool startupRiskAlerted;

        public event Action<NetworkGuardState> StateChanged;
        public event Action<NetworkGuardState> LockdownTriggered;
        public event Action<NetworkGuardState> AutoUnlocked;
        public event Action<NetworkGuardState> StartupGuardRiskDetected;

        public NetworkGuardService(string stateDir, Action<string> logSink)
            : this(stateDir, logSink, new WindowsNetworkGuardPlatform())
        {
        }

        internal NetworkGuardService(string stateDir, Action<string> logSink, INetworkGuardPlatform platform)
        {
            this.stateDir = stateDir;
            this.logSink = logSink ?? (_ => { });
            this.platform = platform;
            configPath = IOPath.Combine(stateDir, "network-guard-config.json");
            statePath = IOPath.Combine(stateDir, "network-guard-state.json");
            config = LoadConfig();
            state = LoadState();
            if (state.Events == null) state.Events = new List<NetworkGuardEvent>();
        }

        public NetworkGuardConfig GetConfig()
        {
            lock (gate) return Clone(config);
        }

        public NetworkGuardState GetState()
        {
            lock (gate) return Clone(state);
        }

        public ClashSnapshot FetchClashSnapshot(NetworkGuardConfig overrideConfig = null)
        {
            NetworkGuardConfig cfg;
            if (overrideConfig != null)
            {
                cfg = Clone(overrideConfig);
                cfg.Normalize();
            }
            else
            {
                lock (gate) cfg = Clone(config);
            }
            return platform.ReadClashSnapshot(cfg);
        }

        public PortOwnerSnapshot InspectPortOwner(int port)
        {
            return platform.CheckPortOwner(port);
        }

        public ExitProbeResult ProbeExitIpDirect(int proxyPort, int timeoutMs)
        {
            return platform.ProbeExitIp(proxyPort, timeoutMs > 0 ? timeoutMs : 4000);
        }

        public NetworkGuardActionResult UpdateConfig(NetworkGuardConfig updated)
        {
            if (updated == null) return FailUnlock("配置不能为空。");
            NetworkGuardConfig next = Clone(updated);
            if (!string.IsNullOrWhiteSpace(updated.ControllerUrl) && !MihomoApiClient.IsSafeLoopbackUrl(updated.ControllerUrl))
                return FailUnlock("控制接口地址仅允许本机回环 HTTP 地址（例如 http://127.0.0.1:9090）。");
            next.Normalize();
            if (next.Enabled && !next.HasBaseline())
                return FailUnlock("启用自动熔断前，请先选择代理组并指定锁定节点或出口 IP。");

            NetworkGuardState snapshot;
            DateTime utcNow = DateTime.UtcNow;
            lock (mutationGate)
            {
                lock (gate)
                {
                    stateVersion++;
                    config = next;
                    SaveConfig();
                    state.ConsecutiveRecoverySuccesses = 0;
                    lastRecoveryProbeUtc = DateTime.MinValue;
                    lastRecoverySuccessUtc = DateTime.MinValue;
                    if (state.Locked)
                    {
                        state.AutoUnlockStatus = config.Enabled && config.HasBaseline() && config.AutoUnlockEnabled &&
                            IsAutoUnlockEligibleReason(state.LockReasonCode)
                            ? "自动解锁待命：规则已更新，等待下一轮固定节点与网络稳定性核验。"
                            : BuildInactiveAutoUnlockStatus(config, state.LockReasonCode);
                    }
                    else
                    {
                        state.AutoUnlockStatus = null;
                    }
                    string targetDesc = string.IsNullOrWhiteSpace(config.ManualGroupName)
                        ? "未指定代理组"
                        : (string.IsNullOrWhiteSpace(config.GateGroupName)
                            ? config.ManualGroupName
                            : (config.GateGroupName + " → " + config.ManualGroupName));
                    string nodeDesc = string.IsNullOrWhiteSpace(config.LockedNodeName) ? "未锁定节点" : config.LockedNodeName;
                    string ipDesc = string.IsNullOrWhiteSpace(config.LockedExitIp) ? "未锁定出口 IP" : config.LockedExitIp;
                    AddEvent("info", "CONFIG_UPDATED", "已更新检查站规则：" + targetDesc + " · " + nodeDesc + " · " + ipDesc + "。", utcNow);
                    logSink("NETWORK-GUARD CONFIG_UPDATED group=" + config.ManualGroupName + " gate=" + config.GateGroupName + " enabled=" + config.Enabled);
                    SaveState();
                    snapshot = Clone(state);
                }
            }
            RaiseStateChanged(snapshot);
            return new NetworkGuardActionResult { Ok = true, Message = "检查站节点与规则配置已保存。", State = snapshot };
        }

        public NetworkGuardActionResult SetEnabled(bool enabled)
        {
            NetworkGuardState snapshot;
            lock (mutationGate)
            {
                lock (gate)
                {
                    if (enabled && !config.HasBaseline())
                        return new NetworkGuardActionResult { Ok = false, Message = "请先通过「配置节点与规则」或「标定当前节点」绑定你的代理组与节点，再开启自动熔断。", State = Clone(state) };
                    if (config.Enabled == enabled)
                        return new NetworkGuardActionResult { Ok = true, Message = enabled ? "自动熔断已开启。" : "自动熔断已暂停。", State = Clone(state) };
                    config.Enabled = enabled;
                    stateVersion++;
                    if (!enabled)
                    {
                        state.ConsecutiveRecoverySuccesses = 0;
                        lastRecoverySuccessUtc = DateTime.MinValue;
                    }
                    else
                    {
                        lastRecoveryProbeUtc = DateTime.MinValue;
                    }
                    if (state.Locked)
                    {
                        state.AutoUnlockStatus = enabled && config.HasBaseline() && config.AutoUnlockEnabled &&
                            IsAutoUnlockEligibleReason(state.LockReasonCode)
                            ? "自动解锁待命：等待下一轮固定节点与网络稳定性核验。"
                            : BuildInactiveAutoUnlockStatus(config, state.LockReasonCode);
                    }
                    SaveConfig();
                    AddEvent(enabled ? "info" : "warn", enabled ? "GUARD_ON" : "GUARD_OFF",
                        enabled ? "已开启网络波动与规则异常自动锁死。" : "已暂停自动熔断监控（现有手动锁定状态不受影响）。", DateTime.UtcNow);
                    SaveState();
                    snapshot = Clone(state);
                }
            }
            RaiseStateChanged(snapshot);
            return new NetworkGuardActionResult { Ok = true, Message = enabled ? "已开启实时自动熔断。" : "已暂停实时自动熔断。", State = snapshot };
        }

        public NetworkGuardActionResult SetAutoUnlockEnabled(bool enabled)
        {
            NetworkGuardState snapshot;
            lock (mutationGate)
            {
                lock (gate)
                {
                    if (config.AutoUnlockEnabled == enabled)
                        return new NetworkGuardActionResult { Ok = true, Message = enabled ? "自动解锁已开启。" : "自动解锁已关闭。", State = Clone(state) };
                    config.AutoUnlockEnabled = enabled;
                    stateVersion++;
                    state.ConsecutiveRecoverySuccesses = 0;
                    lastRecoveryProbeUtc = DateTime.MinValue;
                    lastRecoverySuccessUtc = DateTime.MinValue;
                    if (state.Locked)
                    {
                        state.AutoUnlockStatus = enabled && config.Enabled && config.HasBaseline() &&
                            IsAutoUnlockEligibleReason(state.LockReasonCode)
                            ? "自动解锁已开启，等待下一轮固定节点与网络稳定性核验。"
                            : BuildInactiveAutoUnlockStatus(config, state.LockReasonCode);
                    }
                    else
                    {
                        state.AutoUnlockStatus = null;
                    }
                    SaveConfig();
                    AddEvent("info", enabled ? "AUTO_UNLOCK_ON" : "AUTO_UNLOCK_OFF",
                        enabled
                            ? "已开启稳定自动解锁（确认切回固定节点并连续 " + config.AutoUnlockStableCount + " 次测通一致后自动放行）。"
                            : "已关闭稳定自动解锁（锁死后需人工点击「核验并解锁」恢复）。",
                        DateTime.UtcNow);
                    SaveState();
                    snapshot = Clone(state);
                }
            }
            RaiseStateChanged(snapshot);
            return new NetworkGuardActionResult { Ok = true, Message = enabled ? "已开启稳定自动解锁。" : "已关闭稳定自动解锁。", State = snapshot };
        }

        internal static bool IsAutoUnlockEligibleReason(string lockReasonCode)
        {
            if (string.Equals(lockReasonCode, "MANUAL_LOCK", StringComparison.OrdinalIgnoreCase)) return false;
            if (string.Equals(lockReasonCode, "EXTERNAL_REJECT", StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        static string BuildInactiveAutoUnlockStatus(NetworkGuardConfig cfg, string lockReasonCode)
        {
            if (string.Equals(lockReasonCode, "MANUAL_LOCK", StringComparison.OrdinalIgnoreCase))
                return "手动锁死不自动解锁，请确认安全后手动点击「核验并解锁」。";
            if (string.Equals(lockReasonCode, "EXTERNAL_REJECT", StringComparison.OrdinalIgnoreCase))
                return "外部手动切换 REJECT 触发的锁死不自动解锁，请确认安全后手动点击「核验并解锁」。";
            if (cfg != null && (!cfg.Enabled || !cfg.HasBaseline()))
                return "实时自动熔断未启用，当前锁死需手动点击「核验并解锁」。";
            if (cfg != null && !cfg.AutoUnlockEnabled)
                return "自动解锁已关闭，请确认恢复后手动点击「核验并解锁」。";
            return null;
        }

        static string CheckRecoveryPreconditions(NetworkGuardConfig cfg, ClashSnapshot clash, PortOwnerSnapshot activePortOwner,
            int effectivePort, bool portMismatch, int violatingConnCount)
        {
            if (!clash.Reachable)
                return "自动解锁待命：等待 Clash / Mihomo 核心恢复连接。";
            if (effectivePort <= 0 || !activePortOwner.Listening || !IsExpectedProxyProcess(activePortOwner.ProcessName, cfg.ExpectedProcess))
            {
                string expectedProcLabel = string.IsNullOrWhiteSpace(cfg.ExpectedProcess) ? "Clash/Mihomo 核心" : cfg.ExpectedProcess;
                return "自动解锁待命：等待代理端口 " + effectivePort + " 恢复由 " + expectedProcLabel + " 独占监听。";
            }
            if (portMismatch)
                return "自动解锁待命：等待 Clash 混合端口对齐至 " + cfg.ExpectedPort + "（当前为 " + clash.MixedPort + "）。";
            if (cfg.RequireRuleMode && !string.Equals(clash.Mode, "rule", StringComparison.OrdinalIgnoreCase))
                return "自动解锁待命：等待 Clash 运行模式切回「规则 (rule)」（当前为 " + (clash.Mode ?? "未知") + "）。";

            bool hasGate = !string.IsNullOrWhiteSpace(cfg.GateGroupName);
            bool hasManual = !string.IsNullOrWhiteSpace(cfg.ManualGroupName);
            if (hasGate && !clash.GateGroupPresent)
                return "自动解锁待命：等待 Clash 门控组「" + cfg.GateGroupName + "」就绪。";
            if (hasManual && !clash.ManualGroupPresent)
                return "自动解锁待命：等待代理组「" + cfg.ManualGroupName + "」就绪。";

            if (!hasGate && hasManual && string.Equals(clash.ManualCurrentNode, "REJECT", StringComparison.OrdinalIgnoreCase))
                return "单组模式已将代理组切至 REJECT，不自动改动代理组；请手动点击「核验并解锁」恢复（配置双组门控后支持无人值守自动解锁）。";

            string targetNodeLabel = string.IsNullOrWhiteSpace(cfg.LockedNodeName) ? "安全固定节点" : ("固定节点「" + cfg.LockedNodeName + "」");
            if (hasManual && ClaudeTrafficMatcher.IsForbiddenNodeName(clash.ManualCurrentNode, cfg))
                return "自动解锁待命：等待「" + cfg.ManualGroupName + "」切回" + targetNodeLabel + "（当前在禁止项「" + (clash.ManualCurrentNode ?? "空") + "」）。";
            if (hasManual && cfg.StrictNodeLock && !string.IsNullOrWhiteSpace(cfg.LockedNodeName) &&
                !string.Equals(clash.ManualCurrentNode, cfg.LockedNodeName, StringComparison.Ordinal))
                return "自动解锁待命：等待「" + cfg.ManualGroupName + "」切回" + targetNodeLabel + "（当前为「" + clash.ManualCurrentNode + "」）。";
            if (violatingConnCount > 0)
                return "自动解锁待命：正在清理未按锁定规则走的 Claude 活跃连接，清零后开始核验。";
            return null;
        }

        void ResolveEffectivePort(NetworkGuardConfig cfg, ClashSnapshot clash,
            out int effectivePort, out PortOwnerSnapshot activePortOwner, out bool portMismatch)
        {
            effectivePort = cfg.ExpectedPort > 0 ? cfg.ExpectedPort : clash.MixedPort;
            activePortOwner = effectivePort > 0
                ? platform.CheckPortOwner(effectivePort)
                : new PortOwnerSnapshot { Port = 0 };
            portMismatch = false;
            if (cfg.ExpectedPort > 0 && clash.Reachable && clash.MixedPort > 0 && clash.MixedPort != cfg.ExpectedPort)
            {
                portMismatch = true;
                if (!activePortOwner.Listening)
                {
                    PortOwnerSnapshot altOwner = platform.CheckPortOwner(clash.MixedPort);
                    if (altOwner.Listening)
                    {
                        effectivePort = clash.MixedPort;
                        activePortOwner = altOwner;
                    }
                }
            }
        }

        bool TryCommitUnlock(NetworkGuardConfig cfg, bool hasGate, bool hasManual, bool requireHostsUnlock,
            out HostsSyncResult hostsRes, out string error)
        {
            error = null;
            hostsRes = platform.SyncHostsBlackhole(false, stateDir);
            if (requireHostsUnlock && (hostsRes == null || !hostsRes.Ok))
            {
                string detail = hostsRes != null && !string.IsNullOrWhiteSpace(hostsRes.Detail) ? hostsRes.Detail : "hosts 黑洞解除失败";
                error = "解除系统 hosts 黑洞失败（已保持锁死）：" + detail;
                return false;
            }
            if (hasGate && hasManual)
            {
                string gateErr;
                if (!platform.SetProxySelection(cfg, cfg.GateGroupName, cfg.ManualGroupName, out gateErr))
                {
                    if (requireHostsUnlock || (hostsRes != null && hostsRes.Ok))
                    {
                        HostsSyncResult rollbackRes = platform.SyncHostsBlackhole(true, stateDir);
                        hostsRes = rollbackRes;
                        bool rolledBack = rollbackRes != null && rollbackRes.Ok;
                        error = rolledBack
                            ? ("解除 Clash 门控锁失败（已保持锁死并恢复 hosts 黑洞）：" + gateErr)
                            : ("解除 Clash 门控锁失败，且 hosts 黑洞回滚异常（请检查任务权限）：" + gateErr);
                    }
                    else
                    {
                        error = "解除 Clash 门控锁失败：" + gateErr;
                    }
                    return false;
                }
            }
            return true;
        }

        public NetworkGuardState InspectStatus(bool probeExitIp)
        {
            DateTime utcNow = DateTime.UtcNow;
            NetworkGuardConfig cfg;
            NetworkGuardState snap;
            lock (gate)
            {
                cfg = Clone(config);
                snap = Clone(state);
            }

            StartupGuardSnapshot startupSnap = platform.InspectAndEnforceStartupGuard(false);
            ClashSnapshot clash = platform.ReadClashSnapshot(cfg);
            int effectivePort;
            PortOwnerSnapshot activePortOwner;
            bool portMismatch;
            ResolveEffectivePort(cfg, clash, out effectivePort, out activePortOwner, out portMismatch);
            SystemHardeningSummary hardening = platform.ReadSystemHardening(effectivePort);

            List<ClashConnectionInfo> liveUnblockedClaudeConns = clash.Reachable
                ? clash.Connections.Where(c => ClaudeTrafficMatcher.IsClaudeConnection(c) && !ClaudeTrafficMatcher.IsBlockedChain(c.Chains)).ToList()
                : new List<ClashConnectionInfo>();

            snap.LastAuditUtc = utcNow.ToString("o");
            snap.EffectivePort = effectivePort;
            snap.PortOwnerName = activePortOwner.Listening ? (activePortOwner.ProcessName ?? ("PID " + activePortOwner.Pid)) : "未监听";
            snap.PortOwnerPid = activePortOwner.Pid;
            snap.PortMismatch = portMismatch;
            snap.ClashReachable = clash.Reachable;
            snap.ControllerEndpoint = clash.ControllerEndpoint;
            snap.ClashMode = clash.Mode;
            snap.GateGroupPresent = clash.GateGroupPresent;
            snap.GateCurrentTarget = clash.GateCurrentTarget;
            snap.ManualGroupPresent = clash.ManualGroupPresent;
            snap.ManualCurrentNode = clash.ManualCurrentNode;
            snap.ManualGroupHasReject = clash.ManualGroupHasReject;
            snap.ActiveClaudeConnections = liveUnblockedClaudeConns.Count;
            snap.EdgeDnsHardened = hardening.EdgeDnsHardened;
            snap.FirefoxPolicyLocked = hardening.FirefoxPolicyLocked;
            snap.HostsTaskReady = hardening.HostsTaskReady;

            if (startupSnap != null)
            {
                snap.CoworkServicePresent = startupSnap.CoworkServicePresent;
                snap.CoworkServiceStartType = startupSnap.CoworkServiceStartType;
                snap.CoworkServiceDisabled = startupSnap.CoworkServiceDisabled;
                snap.ClaudeStartupLocked = startupSnap.ClaudeStartupLocked;
                snap.ClaudeStartupState = startupSnap.ClaudeStartupState;
                snap.StartupGuardNeedsElevation = startupSnap.NeedsElevation;
                snap.StartupGuardRisk = !startupSnap.AllDisabled;
                snap.StartupGuardSummary = startupSnap.Summary;
                snap.StartupGuardDetail = startupSnap.Detail;
            }

            if (probeExitIp && effectivePort > 0)
            {
                ExitProbeResult probe = platform.ProbeExitIp(effectivePort, cfg.ProbeTimeoutMs);
                snap.LastProbeUtc = utcNow.ToString("o");
                if (probe.Ok)
                {
                    snap.LastObservedExitIp = probe.ExitIp;
                    snap.LastLatencyMs = probe.LatencyMs;
                    snap.LastProbeError = null;
                }
                else
                {
                    snap.LastProbeError = probe.Error;
                }
            }

            return snap;
        }

        public NetworkGuardState Tick(bool forceExitProbe)
        {
            return Evaluate(forceExitProbe, DateTime.UtcNow);
        }

        public StartupGuardSnapshot EnforceUserStartupGuardNow()
        {
            return platform.InspectAndEnforceStartupGuard(true);
        }

        internal NetworkGuardState Evaluate(bool forceExitProbe, DateTime utcNow)
        {
            lock (evalGate)
            {
                return EvaluateLocked(forceExitProbe, utcNow);
            }
        }

        NetworkGuardState EvaluateLocked(bool forceExitProbe, DateTime utcNow)
        {
            NetworkGuardConfig cfg;
            bool shouldProbe;
            bool shouldAuditStartup;
            long entryVersion;
            bool currentlyLocked;
            string currentLockCode;
            int currentRecoveryCount;
            DateTime lastRecProbeUtc;
            DateTime lastRecSuccessUtc;
            string prevAutoUnlockStatus;
            lock (gate)
            {
                cfg = Clone(config);
                entryVersion = stateVersion;
                currentlyLocked = state.Locked;
                currentLockCode = state.LockReasonCode;
                currentRecoveryCount = state.ConsecutiveRecoverySuccesses;
                lastRecProbeUtc = lastRecoveryProbeUtc;
                lastRecSuccessUtc = lastRecoverySuccessUtc;
                prevAutoUnlockStatus = state.AutoUnlockStatus;
                int interval = state.ConsecutiveProbeFailures > 0 ? cfg.FastRecheckSeconds : cfg.ProbeIntervalSeconds;
                shouldProbe = forceExitProbe || (cfg.Enabled && !state.Locked && (utcNow - lastProbeAttemptUtc).TotalSeconds >= interval);
                shouldAuditStartup = forceExitProbe || lastStartupAuditUtc == DateTime.MinValue || (utcNow - lastStartupAuditUtc).TotalSeconds >= 60;
            }

            StartupGuardSnapshot startupSnap = null;
            if (shouldAuditStartup)
            {
                // Only auto-modify HKCU startup items when the user explicitly enables startup enforcement.
                bool enforceUser = cfg.Enabled && cfg.AutoEnforceStartupGuard;
                startupSnap = platform.InspectAndEnforceStartupGuard(enforceUser);
                lock (gate) lastStartupAuditUtc = utcNow;
            }

            ClashSnapshot clash = platform.ReadClashSnapshot(cfg);
            int effectivePort;
            PortOwnerSnapshot activePortOwner;
            bool portMismatch;
            ResolveEffectivePort(cfg, clash, out effectivePort, out activePortOwner, out portMismatch);

            SystemHardeningSummary hardening = platform.ReadSystemHardening(effectivePort);

            List<ClashConnectionInfo> claudeConns = clash.Reachable
                ? clash.Connections.Where(c => ClaudeTrafficMatcher.IsClaudeConnection(c)).ToList()
                : new List<ClashConnectionInfo>();
            List<ClashConnectionInfo> liveUnblockedClaudeConns = claudeConns
                .Where(c => !ClaudeTrafficMatcher.IsBlockedChain(c.Chains))
                .ToList();
            List<ClashConnectionInfo> violatingConns = cfg.HasBaseline()
                ? liveUnblockedClaudeConns.Where(c => !ClaudeTrafficMatcher.IsConnectionCompliant(c, cfg)).ToList()
                : new List<ClashConnectionInfo>();

            bool newlyLocked = false;
            bool autoUnlockedNow = false;
            bool readyToAttemptAutoUnlock = false;
            string tripCode = null;
            string tripReason = null;
            ExitProbeResult probe = null;
            int killedNow = 0;
            HostsSyncResult hostsRes = null;

            int nextRecoveryCount = currentRecoveryCount;
            string nextAutoUnlockStatus = prevAutoUnlockStatus;
            bool recoveryProbeAttempted = false;
            bool recoveryWindowReset = false;
            DateTime nextRecoverySuccessUtc = lastRecSuccessUtc;
            string autoUnlockFailedMsg = null;

            bool hasGate = !string.IsNullOrWhiteSpace(cfg.GateGroupName);
            bool hasManual = !string.IsNullOrWhiteSpace(cfg.ManualGroupName);

            if (!currentlyLocked && cfg.Enabled && cfg.HasBaseline())
            {
                if (!clash.Reachable)
                {
                    tripCode = "CLASH_DOWN";
                    tripReason = "Clash / Mihomo 核心离线或控制接口不可达（" + (clash.Error ?? "无响应") + "），已立即暂停锁死 Claude / Anthropic 访问。";
                }
                else if (effectivePort <= 0 || !activePortOwner.Listening || !IsExpectedProxyProcess(activePortOwner.ProcessName, cfg.ExpectedProcess))
                {
                    tripCode = "PORT_OWNER_DRIFT";
                    string expectedProcLabel = string.IsNullOrWhiteSpace(cfg.ExpectedProcess) ? "Clash/Mihomo 核心" : cfg.ExpectedProcess;
                    tripReason = "代理端口 " + effectivePort + " 未由 " + expectedProcLabel + " 独占监听（当前：" +
                        (activePortOwner.Listening ? (activePortOwner.ProcessName ?? ("PID " + activePortOwner.Pid)) : "未监听") + "），已立即锁死。";
                }
                else if (portMismatch)
                {
                    tripCode = "PORT_MISMATCH";
                    tripReason = "Clash 当前混合端口为 " + clash.MixedPort + "，与锁定端口 " + cfg.ExpectedPort + " 不一致，已立即锁死。";
                }
                else if (cfg.RequireRuleMode && !string.Equals(clash.Mode, "rule", StringComparison.OrdinalIgnoreCase))
                {
                    tripCode = "MODE_DRIFT";
                    tripReason = "Clash 运行模式已变为「" + (clash.Mode ?? "未知") + "」（非 rule 规则模式），已立即暂停锁死。";
                }
                else if (hasGate && !clash.GateGroupPresent)
                {
                    tripCode = "GATE_MISSING";
                    tripReason = "Clash 当前配置缺少门控组「" + cfg.GateGroupName + "」，已立即锁死。";
                }
                else if (hasGate && string.Equals(clash.GateCurrentTarget, "REJECT", StringComparison.OrdinalIgnoreCase))
                {
                    tripCode = "EXTERNAL_REJECT";
                    tripReason = "检测到门控组「" + cfg.GateGroupName + "」已被切换为 REJECT，检查站同步进入锁死状态并切断现存连接。";
                }
                else if (hasGate && hasManual && !string.Equals(clash.GateCurrentTarget, cfg.ManualGroupName, StringComparison.Ordinal))
                {
                    tripCode = "GATE_TAMPERED";
                    tripReason = "门控组「" + cfg.GateGroupName + "」已偏离至「" + (clash.GateCurrentTarget ?? "空") + "」（应为「" + cfg.ManualGroupName + "」），已立即锁死。";
                }
                else if (hasManual && !clash.ManualGroupPresent)
                {
                    tripCode = "GROUP_MISSING";
                    tripReason = "Clash 当前配置缺少代理组「" + cfg.ManualGroupName + "」，已立即锁死。";
                }
                else if (hasManual && ClaudeTrafficMatcher.IsForbiddenNodeName(clash.ManualCurrentNode, cfg))
                {
                    tripCode = "NODE_FORBIDDEN";
                    tripReason = "「" + cfg.ManualGroupName + "」当前选中了禁止项「" + (clash.ManualCurrentNode ?? "空") + "」（禁止直连/自动选择），已立即锁死。";
                }
                else if (hasManual && cfg.StrictNodeLock && !string.IsNullOrWhiteSpace(cfg.LockedNodeName) &&
                    !string.Equals(clash.ManualCurrentNode, cfg.LockedNodeName, StringComparison.Ordinal))
                {
                    tripCode = "NODE_DRIFT";
                    tripReason = "「" + cfg.ManualGroupName + "」节点已从锁定节点「" + cfg.LockedNodeName + "」漂移至「" + clash.ManualCurrentNode + "」，已立即锁死。";
                }
                else if (violatingConns.Count > 0)
                {
                    ClashConnectionInfo first = violatingConns[0];
                    string target = !string.IsNullOrWhiteSpace(first.Host) ? first.Host :
                        (!string.IsNullOrWhiteSpace(first.SniffHost) ? first.SniffHost : first.Process);
                    tripCode = "RULE_VIOLATION";
                    tripReason = "发现未按锁定规则走的 Claude / Anthropic 连接（" + target + " -> " + string.Join(" → ", first.Chains) + "），已立即切断并锁死。";
                }
                else if (shouldProbe && effectivePort > 0)
                {
                    lock (gate) lastProbeAttemptUtc = utcNow;
                    probe = platform.ProbeExitIp(effectivePort, cfg.ProbeTimeoutMs);
                    bool staleAfterProbe;
                    lock (gate) staleAfterProbe = (stateVersion != entryVersion);
                    if (staleAfterProbe)
                    {
                        lock (gate) return Clone(state);
                    }
                    if (probe.Ok)
                    {
                        if (cfg.StrictIpLock && !string.IsNullOrWhiteSpace(cfg.LockedExitIp) &&
                            !string.Equals(probe.ExitIp, cfg.LockedExitIp, StringComparison.OrdinalIgnoreCase))
                        {
                            tripCode = "EXIT_IP_CHANGED";
                            tripReason = "检测到出口 IP 发生漂移（实测 " + probe.ExitIp + "，锁定基准应为 " + cfg.LockedExitIp + "），已立即暂停锁死！";
                        }
                    }
                    else
                    {
                        int nextFailures;
                        lock (gate) nextFailures = state.ConsecutiveProbeFailures + 1;
                        if (nextFailures >= Math.Max(1, cfg.MaxConsecutiveFlapFailures))
                        {
                            tripCode = "NETWORK_FLUCTUATION";
                            tripReason = "连续 " + nextFailures + " 次出口代理探测失败（" + (probe.Error ?? "网络超时/波动") + "），判定发生网络波动，已立即暂停锁死！";
                        }
                    }
                }
            }
            else if (!currentlyLocked && forceExitProbe && clash.Reachable && effectivePort > 0)
            {
                // Passive read-only exit IP check when user clicks "立即检测" even before enabling auto-lock.
                lock (gate) lastProbeAttemptUtc = utcNow;
                probe = platform.ProbeExitIp(effectivePort, cfg.ProbeTimeoutMs);
            }
            else if (currentlyLocked)
            {
                bool autoEligible = cfg.Enabled && cfg.HasBaseline() && cfg.AutoUnlockEnabled && IsAutoUnlockEligibleReason(currentLockCode);
                if (!autoEligible)
                {
                    nextRecoveryCount = 0;
                    recoveryWindowReset = true;
                    nextAutoUnlockStatus = BuildInactiveAutoUnlockStatus(cfg, currentLockCode);
                }
                else
                {
                    int stableTarget = Math.Max(1, cfg.AutoUnlockStableCount);
                    int recInterval = Math.Max(1, cfg.AutoUnlockProbeIntervalSeconds);
                    string blocker = CheckRecoveryPreconditions(cfg, clash, activePortOwner, effectivePort, portMismatch, violatingConns.Count);
                    if (blocker != null)
                    {
                        nextRecoveryCount = 0;
                        recoveryWindowReset = true;
                        nextAutoUnlockStatus = blocker;
                    }
                    else
                    {
                        bool recoveryDue = lastRecProbeUtc == DateTime.MinValue || (utcNow - lastRecProbeUtc).TotalSeconds >= recInterval;
                        if (recoveryDue || forceExitProbe)
                        {
                            recoveryProbeAttempted = true;
                            probe = platform.ProbeExitIp(effectivePort, cfg.ProbeTimeoutMs);
                            bool staleAfterProbe;
                            lock (gate) staleAfterProbe = (stateVersion != entryVersion);
                            if (staleAfterProbe)
                            {
                                lock (gate) return Clone(state);
                            }

                            if (probe.Ok)
                            {
                                bool ipOk = !cfg.StrictIpLock || string.IsNullOrWhiteSpace(cfg.LockedExitIp) ||
                                    string.Equals(probe.ExitIp, cfg.LockedExitIp, StringComparison.OrdinalIgnoreCase);
                                if (ipOk)
                                {
                                    bool windowElapsed = currentRecoveryCount == 0 ||
                                        lastRecSuccessUtc == DateTime.MinValue ||
                                        (utcNow - lastRecSuccessUtc).TotalSeconds >= recInterval;
                                    if (windowElapsed)
                                    {
                                        nextRecoveryCount = currentRecoveryCount + 1;
                                        nextRecoverySuccessUtc = utcNow;
                                    }
                                    else
                                    {
                                        nextRecoveryCount = currentRecoveryCount;
                                    }

                                    if (nextRecoveryCount >= stableTarget)
                                    {
                                        readyToAttemptAutoUnlock = true;
                                    }
                                    else
                                    {
                                        nextAutoUnlockStatus = "自动解锁核验中：固定节点已就位，网络稳定确认 " + nextRecoveryCount + "/" + stableTarget +
                                            "（出口 " + probe.ExitIp + " · " + probe.LatencyMs + " ms），达标后自动放行。";
                                    }
                                }
                                else
                                {
                                    nextRecoveryCount = 0;
                                    recoveryWindowReset = true;
                                    nextAutoUnlockStatus = "自动解锁等待中：实测出口 IP 为 " + probe.ExitIp + "（应为 " + cfg.LockedExitIp + "），稳定计数已清零。";
                                }
                            }
                            else
                            {
                                nextRecoveryCount = 0;
                                recoveryWindowReset = true;
                                nextAutoUnlockStatus = "自动解锁等待中：固定节点已就位，出口代理仍不稳定（" + (probe.Error ?? "探测超时") + "），稍后复核。";
                            }
                        }
                        else if (string.IsNullOrWhiteSpace(nextAutoUnlockStatus))
                        {
                            nextAutoUnlockStatus = nextRecoveryCount > 0
                                ? ("自动解锁核验中：固定节点已就位，网络稳定确认 " + nextRecoveryCount + "/" + stableTarget + "，等待下一次稳定采样。")
                                : "自动解锁待命：固定节点已就位，等待稳定核验采样。";
                        }
                    }
                }
            }

            // Serialize external mutations (Clash gate / kill / hosts) + atomic state commit under mutationGate.
            NetworkGuardState snapshot;
            bool fireLockAlert = false;
            bool fireAutoUnlockAlert = false;
            bool fireStartupRiskAlert = false;
            lock (mutationGate)
            {
                bool staleNow;
                bool currentLockedInGate;
                bool currentEnabledInGate;
                bool currentAutoUnlockInGate;
                bool currentHasBaselineInGate;
                string currentReasonInGate;
                bool currentHostsActiveInGate;
                lock (gate)
                {
                    staleNow = (stateVersion != entryVersion);
                    currentLockedInGate = state.Locked;
                    currentEnabledInGate = config.Enabled;
                    currentAutoUnlockInGate = config.AutoUnlockEnabled;
                    currentHasBaselineInGate = config.HasBaseline();
                    currentReasonInGate = state.LockReasonCode;
                    currentHostsActiveInGate = state.HostsBlackholeActive;
                }
                if (staleNow)
                {
                    lock (gate) return Clone(state);
                }

                if (readyToAttemptAutoUnlock && currentLockedInGate && currentEnabledInGate && currentHasBaselineInGate &&
                    currentAutoUnlockInGate && IsAutoUnlockEligibleReason(currentReasonInGate))
                {
                    // Re-read Clash snapshot & port ownership inside mutationGate to close TOCTOU window during ProbeExitIp.
                    clash = platform.ReadClashSnapshot(cfg);
                    ResolveEffectivePort(cfg, clash, out effectivePort, out activePortOwner, out portMismatch);
                    claudeConns = clash.Reachable
                        ? clash.Connections.Where(c => ClaudeTrafficMatcher.IsClaudeConnection(c)).ToList()
                        : new List<ClashConnectionInfo>();
                    liveUnblockedClaudeConns = claudeConns
                        .Where(c => !ClaudeTrafficMatcher.IsBlockedChain(c.Chains))
                        .ToList();
                    violatingConns = cfg.HasBaseline()
                        ? liveUnblockedClaudeConns.Where(c => !ClaudeTrafficMatcher.IsConnectionCompliant(c, cfg)).ToList()
                        : new List<ClashConnectionInfo>();

                    string recheckBlocker = CheckRecoveryPreconditions(cfg, clash, activePortOwner, effectivePort, portMismatch, violatingConns.Count);
                    if (recheckBlocker != null)
                    {
                        nextRecoveryCount = 0;
                        recoveryWindowReset = true;
                        nextAutoUnlockStatus = recheckBlocker;
                    }
                    else
                    {
                        bool requireHostsUnlock = currentHostsActiveInGate || hardening.HostsTaskReady;
                        string unlockErr;
                        if (TryCommitUnlock(cfg, hasGate, hasManual, requireHostsUnlock, out hostsRes, out unlockErr))
                        {
                            autoUnlockedNow = true;
                            nextRecoveryCount = 0;
                            nextAutoUnlockStatus = null;
                        }
                        else
                        {
                            nextRecoveryCount = 0;
                            recoveryWindowReset = true;
                            autoUnlockFailedMsg = unlockErr;
                            nextAutoUnlockStatus = "自动解锁提交失败，已保持锁死并重置核验（" + unlockErr + "）。";
                        }
                    }
                }

                if (tripCode != null)
                {
                    if (!currentLockedInGate && currentEnabledInGate && currentHasBaselineInGate)
                    {
                        newlyLocked = true;
                        ApplyClashReject(cfg, clash);
                        killedNow = platform.CloseConnections(cfg, liveUnblockedClaudeConns.Select(c => c.Id));
                        hostsRes = platform.SyncHostsBlackhole(true, stateDir);
                    }
                }
                else if (currentlyLocked && !autoUnlockedNow && currentLockedInGate)
                {
                    EnforceLockedClashReject(cfg, clash);
                    if (liveUnblockedClaudeConns.Count > 0)
                        killedNow = platform.CloseConnections(cfg, liveUnblockedClaudeConns.Select(c => c.Id));
                    if (hostsRes == null && !currentHostsActiveInGate && hardening.HostsTaskReady)
                        hostsRes = platform.SyncHostsBlackhole(true, stateDir);
                }

                lock (gate)
                {
                    state.LastAuditUtc = utcNow.ToString("o");
                    state.EffectivePort = effectivePort;
                    state.PortOwnerName = activePortOwner.Listening ? (activePortOwner.ProcessName ?? ("PID " + activePortOwner.Pid)) : "未监听";
                    state.PortOwnerPid = activePortOwner.Pid;
                    state.PortMismatch = portMismatch;
                    state.ClashReachable = clash.Reachable;
                    state.ControllerEndpoint = clash.ControllerEndpoint;
                    state.ClashMode = clash.Mode;
                    state.GateGroupPresent = clash.GateGroupPresent;
                    state.GateCurrentTarget = autoUnlockedNow && hasGate && hasManual
                        ? cfg.ManualGroupName
                        : (newlyLocked && clash.Reachable && clash.GateGroupPresent ? "REJECT" : clash.GateCurrentTarget);
                    state.ManualGroupPresent = clash.ManualGroupPresent;
                    state.ManualCurrentNode = newlyLocked && !clash.GateGroupPresent && clash.ManualGroupPresent && clash.ManualGroupHasReject
                        ? "REJECT"
                        : clash.ManualCurrentNode;
                    state.ManualGroupHasReject = clash.ManualGroupHasReject;
                    state.ActiveClaudeConnections = liveUnblockedClaudeConns.Count;
                    state.EdgeDnsHardened = hardening.EdgeDnsHardened;
                    state.FirefoxPolicyLocked = hardening.FirefoxPolicyLocked;
                    state.HostsTaskReady = hardening.HostsTaskReady;

                    if (startupSnap != null)
                    {
                        bool prevRisk = state.StartupGuardRisk;
                        state.CoworkServicePresent = startupSnap.CoworkServicePresent;
                        state.CoworkServiceStartType = startupSnap.CoworkServiceStartType;
                        state.CoworkServiceDisabled = startupSnap.CoworkServiceDisabled;
                        state.ClaudeStartupLocked = startupSnap.ClaudeStartupLocked;
                        state.ClaudeStartupState = startupSnap.ClaudeStartupState;
                        state.StartupGuardNeedsElevation = startupSnap.NeedsElevation;
                        state.StartupGuardRisk = !startupSnap.AllDisabled;
                        state.StartupGuardSummary = startupSnap.Summary;
                        state.StartupGuardDetail = startupSnap.Detail;

                        if (startupSnap.AutoFixedItems != null && startupSnap.AutoFixedItems.Count > 0)
                        {
                            string fixedMsg = "防自启巡检已自动压制 Claude/Cowork 自启项：" + string.Join("；", startupSnap.AutoFixedItems.ToArray());
                            AddEvent("info", "STARTUP_AUTO_BLOCKED", fixedMsg, utcNow);
                            logSink("NETWORK-GUARD STARTUP_AUTO_BLOCKED " + fixedMsg);
                        }

                        if (state.StartupGuardRisk)
                        {
                            if (cfg.Enabled && (!prevRisk || !startupRiskAlerted))
                            {
                                startupRiskAlerted = true;
                                fireStartupRiskAlert = true;
                                string riskMsg = (startupSnap.Summary ?? "检测到 Claude/Cowork 自启动风险") + "（可在检查站点击「一键禁用自启」处理）。";
                                AddEvent("warn", "STARTUP_RISK", riskMsg, utcNow);
                                logSink("NETWORK-GUARD STARTUP_RISK " + riskMsg);
                            }
                        }
                        else
                        {
                            if (prevRisk)
                            {
                                AddEvent("info", "STARTUP_SECURED", "Claude / Cowork 开机自启动已全部禁止：" + (startupSnap.Summary ?? "全部安全"), utcNow);
                                logSink("NETWORK-GUARD STARTUP_SECURED " + startupSnap.Summary);
                            }
                            startupRiskAlerted = false;
                        }
                    }

                    if (killedNow > 0) state.TotalKilledConnections += killedNow;
                    if (hostsRes != null)
                    {
                        if (hostsRes.Ok)
                            state.HostsBlackholeActive = hostsRes.AppliedLock;
                        else if (hostsRes.AppliedLock)
                            state.HostsBlackholeActive = true;
                        state.HostsSyncDetail = hostsRes.Detail;
                    }

                    if (probe != null)
                    {
                        state.LastProbeUtc = utcNow.ToString("o");
                        if (probe.Ok)
                        {
                            state.LastObservedExitIp = probe.ExitIp;
                            state.LastLatencyMs = probe.LatencyMs;
                            state.LastProbeError = null;
                            state.ConsecutiveProbeFailures = 0;
                            state.PendingWarning = null;
                        }
                        else
                        {
                            state.LastProbeError = probe.Error;
                            if (!currentlyLocked && cfg.Enabled && cfg.HasBaseline())
                            {
                                state.ConsecutiveProbeFailures++;
                                if (tripCode == null)
                                {
                                    state.PendingWarning = "检测到第 " + state.ConsecutiveProbeFailures + "/" + cfg.MaxConsecutiveFlapFailures +
                                        " 次出口探测异常，将在 " + cfg.FastRecheckSeconds + " 秒后复核；若继续失败将自动锁死。";
                                    AddEvent("warn", "PROBE_RETRY", state.PendingWarning + "（" + probe.Error + "）", utcNow);
                                }
                            }
                        }
                    }

                    if (newlyLocked)
                    {
                        stateVersion++;
                        state.Locked = true;
                        state.LockReasonCode = tripCode;
                        state.LockReason = tripReason;
                        state.LockedAtUtc = utcNow.ToString("o");
                        state.PendingWarning = null;
                        state.ConsecutiveRecoverySuccesses = 0;
                        lastRecoveryProbeUtc = utcNow;
                        lastRecoverySuccessUtc = DateTime.MinValue;
                        bool singleRejectedOnLock = !hasGate && hasManual &&
                            string.Equals(state.ManualCurrentNode, "REJECT", StringComparison.OrdinalIgnoreCase);
                        state.AutoUnlockStatus = !cfg.Enabled || !cfg.HasBaseline() || !cfg.AutoUnlockEnabled || !IsAutoUnlockEligibleReason(tripCode)
                            ? BuildInactiveAutoUnlockStatus(cfg, tripCode)
                            : (singleRejectedOnLock
                                ? "单组模式已将代理组切至 REJECT，不自动改动代理组；请手动点击「核验并解锁」恢复（配置双组门控后支持无人值守自动解锁）。"
                                : "自动解锁待命：将在确认切回固定节点并连续 " + Math.Max(1, cfg.AutoUnlockStableCount) + " 次稳定测通后自动放行。");
                        alertPendingForCurrentLock = true;
                        fireLockAlert = true;
                        AddEvent("lock", tripCode, tripReason + (killedNow > 0 ? "（已断开 " + killedNow + " 条活跃连接）" : ""), utcNow);
                        logSink("NETWORK-GUARD LOCKDOWN [" + tripCode + "] " + tripReason);
                    }
                    else if (autoUnlockedNow)
                    {
                        stateVersion++;
                        state.Locked = false;
                        state.LockReasonCode = null;
                        state.LockReason = null;
                        state.LockedAtUtc = null;
                        state.ConsecutiveProbeFailures = 0;
                        state.ConsecutiveRecoverySuccesses = 0;
                        state.AutoUnlockStatus = null;
                        state.PendingWarning = null;
                        state.HostsBlackholeActive = false;
                        lastProbeAttemptUtc = utcNow;
                        lastRecoveryProbeUtc = DateTime.MinValue;
                        lastRecoverySuccessUtc = DateTime.MinValue;
                        alertPendingForCurrentLock = false;
                        fireAutoUnlockAlert = true;
                        int stableTarget = Math.Max(1, cfg.AutoUnlockStableCount);
                        string nodeLabel = string.IsNullOrWhiteSpace(clash.ManualCurrentNode) ? "固定节点" : ("固定节点「" + clash.ManualCurrentNode + "」");
                        string autoMsg = "已连续 " + stableTarget + " 次核验稳定并自动解锁：" + nodeLabel +
                            "，出口 IP " + probe.ExitIp + "（" + probe.LatencyMs + " ms）。";
                        AddEvent("unlock", "AUTO_UNLOCKED", autoMsg, utcNow);
                        logSink("NETWORK-GUARD AUTO_UNLOCKED ip=" + probe.ExitIp + " node=" + clash.ManualCurrentNode);
                    }
                    else if (currentlyLocked)
                    {
                        state.ConsecutiveRecoverySuccesses = nextRecoveryCount;
                        state.AutoUnlockStatus = nextAutoUnlockStatus;
                        if (recoveryProbeAttempted) lastRecoveryProbeUtc = utcNow;
                        else if (recoveryWindowReset) lastRecoveryProbeUtc = DateTime.MinValue;
                        lastRecoverySuccessUtc = recoveryWindowReset ? DateTime.MinValue : nextRecoverySuccessUtc;
                        if (!string.IsNullOrEmpty(autoUnlockFailedMsg))
                        {
                            AddEvent("warn", "AUTO_UNLOCK_FAILED", autoUnlockFailedMsg, utcNow);
                            logSink("NETWORK-GUARD AUTO_UNLOCK_FAILED " + autoUnlockFailedMsg);
                        }
                        if (killedNow > 0)
                            AddEvent("warn", "ENFORCE_KILL", "锁死状态下拦截并断开了 " + killedNow + " 条新的 Claude / Anthropic 连接。", utcNow);
                    }
                    else
                    {
                        state.ConsecutiveRecoverySuccesses = 0;
                        state.AutoUnlockStatus = null;
                    }

                    SaveState();
                    snapshot = Clone(state);
                }
            }

            RaiseStateChanged(snapshot);
            if (fireLockAlert)
            {
                var handler = LockdownTriggered;
                if (handler != null) handler(snapshot);
            }
            if (fireAutoUnlockAlert)
            {
                var handler = AutoUnlocked;
                if (handler != null) handler(snapshot);
            }
            if (fireStartupRiskAlert)
            {
                var handler = StartupGuardRiskDetected;
                if (handler != null) handler(snapshot);
            }
            return snapshot;
        }

        void ApplyClashReject(NetworkGuardConfig cfg, ClashSnapshot clash)
        {
            if (clash == null || !clash.Reachable) return;
            string err;
            if (!string.IsNullOrWhiteSpace(cfg.GateGroupName) && clash.GateGroupPresent)
            {
                platform.SetProxySelection(cfg, cfg.GateGroupName, "REJECT", out err);
                clash.GateCurrentTarget = "REJECT";
            }
            else if (!string.IsNullOrWhiteSpace(cfg.ManualGroupName) && clash.ManualGroupPresent && clash.ManualGroupHasReject)
            {
                platform.SetProxySelection(cfg, cfg.ManualGroupName, "REJECT", out err);
                clash.ManualCurrentNode = "REJECT";
            }
        }

        void EnforceLockedClashReject(NetworkGuardConfig cfg, ClashSnapshot clash)
        {
            if (clash == null || !clash.Reachable) return;
            string err;
            if (!string.IsNullOrWhiteSpace(cfg.GateGroupName) && clash.GateGroupPresent &&
                !string.Equals(clash.GateCurrentTarget, "REJECT", StringComparison.OrdinalIgnoreCase))
            {
                platform.SetProxySelection(cfg, cfg.GateGroupName, "REJECT", out err);
                clash.GateCurrentTarget = "REJECT";
            }
            else if (string.IsNullOrWhiteSpace(cfg.GateGroupName) &&
                !string.IsNullOrWhiteSpace(cfg.ManualGroupName) && clash.ManualGroupPresent && clash.ManualGroupHasReject &&
                !string.Equals(clash.ManualCurrentNode, "REJECT", StringComparison.OrdinalIgnoreCase))
            {
                platform.SetProxySelection(cfg, cfg.ManualGroupName, "REJECT", out err);
                clash.ManualCurrentNode = "REJECT";
            }
        }

        public NetworkGuardActionResult ManualLock(string reason)
        {
            DateTime utcNow = DateTime.UtcNow;
            NetworkGuardState snapshot;
            lock (mutationGate)
            {
                NetworkGuardConfig cfg;
                lock (gate) cfg = Clone(config);
                ClashSnapshot clash = platform.ReadClashSnapshot(cfg);
                ApplyClashReject(cfg, clash);
                var ids = clash.Reachable
                    ? clash.Connections.Where(c => ClaudeTrafficMatcher.IsClaudeConnection(c) && !ClaudeTrafficMatcher.IsBlockedChain(c.Chains)).Select(c => c.Id).ToList()
                    : new List<string>();
                int killed = platform.CloseConnections(cfg, ids);
                HostsSyncResult hostsRes = platform.SyncHostsBlackhole(true, stateDir);

                lock (gate)
                {
                    stateVersion++;
                    state.Locked = true;
                    state.LockReasonCode = "MANUAL_LOCK";
                    state.LockReason = string.IsNullOrWhiteSpace(reason) ? "由用户手动触发紧急暂停锁死。" : reason;
                    state.LockedAtUtc = utcNow.ToString("o");
                    if (clash.Reachable && clash.GateGroupPresent) state.GateCurrentTarget = "REJECT";
                    else if (clash.Reachable && clash.ManualGroupPresent && clash.ManualGroupHasReject) state.ManualCurrentNode = "REJECT";
                    state.TotalKilledConnections += killed;
                    state.HostsBlackholeActive = hostsRes != null && hostsRes.Ok && hostsRes.AppliedLock;
                    state.HostsSyncDetail = hostsRes != null ? hostsRes.Detail : state.HostsSyncDetail;
                    state.PendingWarning = null;
                    state.ConsecutiveRecoverySuccesses = 0;
                    state.AutoUnlockStatus = BuildInactiveAutoUnlockStatus(config, "MANUAL_LOCK");
                    lastRecoveryProbeUtc = utcNow;
                    lastRecoverySuccessUtc = DateTime.MinValue;
                    alertPendingForCurrentLock = false;
                    AddEvent("lock", "MANUAL_LOCK", state.LockReason + (killed > 0 ? "（已断开 " + killed + " 条连接）" : ""), utcNow);
                    logSink("NETWORK-GUARD MANUAL_LOCK killed=" + killed);
                    SaveState();
                    snapshot = Clone(state);
                }
            }
            RaiseStateChanged(snapshot);
            return new NetworkGuardActionResult { Ok = true, Message = "已暂停锁死 Claude / Anthropic 相关流量。", State = snapshot };
        }

        public NetworkGuardActionResult VerifyAndUnlock(bool autoRestoreManualNode)
        {
            DateTime utcNow = DateTime.UtcNow;
            NetworkGuardConfig cfg;
            long entryVersion;
            lock (gate)
            {
                cfg = Clone(config);
                entryVersion = stateVersion;
            }

            ClashSnapshot clash = platform.ReadClashSnapshot(cfg);
            if (!clash.Reachable)
                return FailUnlock("无法解锁：Clash / Mihomo 核心未运行或控制接口不可达。");

            int effectivePort = cfg.ExpectedPort > 0 ? cfg.ExpectedPort : clash.MixedPort;
            if (cfg.ExpectedPort > 0 && clash.MixedPort > 0 && clash.MixedPort != cfg.ExpectedPort)
                return FailUnlock("无法解锁：Clash 当前端口为 " + clash.MixedPort + "，与锁定端口 " + cfg.ExpectedPort + " 不一致。");

            PortOwnerSnapshot portOwner = platform.CheckPortOwner(effectivePort);
            if (effectivePort <= 0 || !portOwner.Listening || !IsExpectedProxyProcess(portOwner.ProcessName, cfg.ExpectedProcess))
            {
                string expectedProcLabel = string.IsNullOrWhiteSpace(cfg.ExpectedProcess) ? "Clash/Mihomo 核心" : cfg.ExpectedProcess;
                return FailUnlock("无法解锁：代理端口 " + effectivePort + " 当前未由 " + expectedProcLabel + " 独占监听。");
            }

            if (cfg.RequireRuleMode && !string.Equals(clash.Mode, "rule", StringComparison.OrdinalIgnoreCase))
                return FailUnlock("无法解锁：请先将 Clash 模式切回「规则 (rule)」（当前为 " + (clash.Mode ?? "未知") + "）。");

            bool hasGate = !string.IsNullOrWhiteSpace(cfg.GateGroupName);
            bool hasManual = !string.IsNullOrWhiteSpace(cfg.ManualGroupName);

            if (hasGate && !clash.GateGroupPresent)
                return FailUnlock("无法解锁：Clash 配置缺少门控组「" + cfg.GateGroupName + "」，请先检查或重载 Clash。");
            if (hasManual && !clash.ManualGroupPresent)
                return FailUnlock("无法解锁：Clash 配置缺少代理组「" + cfg.ManualGroupName + "」。");

            bool singleGroupWasRejected = !hasGate && hasManual &&
                string.Equals(clash.ManualCurrentNode, "REJECT", StringComparison.OrdinalIgnoreCase);

            if (hasManual && !string.IsNullOrWhiteSpace(cfg.LockedNodeName) &&
                (autoRestoreManualNode || singleGroupWasRejected) &&
                !string.Equals(clash.ManualCurrentNode, cfg.LockedNodeName, StringComparison.Ordinal))
            {
                string restoreErr;
                if (!platform.SetProxySelection(cfg, cfg.ManualGroupName, cfg.LockedNodeName, out restoreErr))
                    return FailUnlock("切回锁定节点失败：" + restoreErr);
                clash = platform.ReadClashSnapshot(cfg);
            }

            if (hasManual && ClaudeTrafficMatcher.IsForbiddenNodeName(clash.ManualCurrentNode, cfg))
                return FailUnlock("无法解锁：「" + cfg.ManualGroupName + "」当前在禁止项「" + (clash.ManualCurrentNode ?? "空") + "」，请先切回安全节点。");

            if (hasManual && cfg.StrictNodeLock && !string.IsNullOrWhiteSpace(cfg.LockedNodeName) &&
                !string.Equals(clash.ManualCurrentNode, cfg.LockedNodeName, StringComparison.Ordinal))
                return FailUnlock("无法解锁：「" + cfg.ManualGroupName + "」当前为「" + clash.ManualCurrentNode + "」，与锁定节点「" + cfg.LockedNodeName + "」不一致。");

            ExitProbeResult probe = platform.ProbeExitIp(effectivePort, cfg.ProbeTimeoutMs);
            if (!probe.Ok)
            {
                if (singleGroupWasRejected) ApplyClashReject(cfg, clash);
                return FailUnlock("无法解锁：出口代理仍不稳定或不可达（" + probe.Error + "）。");
            }

            if (cfg.StrictIpLock && !string.IsNullOrWhiteSpace(cfg.LockedExitIp) &&
                !string.Equals(probe.ExitIp, cfg.LockedExitIp, StringComparison.OrdinalIgnoreCase))
            {
                if (singleGroupWasRejected) ApplyClashReject(cfg, clash);
                return FailUnlock("无法解锁：当前实测出口 IP 为 " + probe.ExitIp + "，与锁定基准 IP " + cfg.LockedExitIp + " 不符！");
            }

            SystemHardeningSummary hardening = platform.ReadSystemHardening(effectivePort);
            NetworkGuardState snapshot = null;
            string failMessage = null;
            lock (mutationGate)
            {
                bool staleBeforeCommit;
                bool requireHostsUnlock;
                lock (gate)
                {
                    staleBeforeCommit = (stateVersion != entryVersion);
                    requireHostsUnlock = state.HostsBlackholeActive || hardening.HostsTaskReady;
                }
                if (staleBeforeCommit)
                {
                    if (singleGroupWasRejected) ApplyClashReject(cfg, clash);
                    failMessage = "无法解锁：核验期间检查站状态已发生变更，请重新核验。";
                }
                else
                {
                    clash = platform.ReadClashSnapshot(cfg);
                    bool pm;
                    ResolveEffectivePort(cfg, clash, out effectivePort, out portOwner, out pm);
                    if (!clash.Reachable)
                        failMessage = "无法解锁：核验期间 Clash / Mihomo 核心已离线。";
                    else if (pm)
                        failMessage = "无法解锁：核验期间 Clash 混合端口已发生变化。";
                    else if (effectivePort <= 0 || !portOwner.Listening || !IsExpectedProxyProcess(portOwner.ProcessName, cfg.ExpectedProcess))
                        failMessage = "无法解锁：核验期间代理端口 " + effectivePort + " 归属发生变化。";
                    else if (cfg.RequireRuleMode && !string.Equals(clash.Mode, "rule", StringComparison.OrdinalIgnoreCase))
                        failMessage = "无法解锁：核验期间 Clash 模式已偏离 rule（当前为 " + (clash.Mode ?? "未知") + "）。";
                    else if (hasGate && !clash.GateGroupPresent)
                        failMessage = "无法解锁：核验期间缺少门控组「" + cfg.GateGroupName + "」。";
                    else if (hasManual && (!clash.ManualGroupPresent || ClaudeTrafficMatcher.IsForbiddenNodeName(clash.ManualCurrentNode, cfg) ||
                        (cfg.StrictNodeLock && !string.IsNullOrWhiteSpace(cfg.LockedNodeName) &&
                         !string.Equals(clash.ManualCurrentNode, cfg.LockedNodeName, StringComparison.Ordinal))))
                        failMessage = "无法解锁：核验期间「" + cfg.ManualGroupName + "」节点已偏离锁定节点。";

                    if (failMessage != null)
                    {
                        if (singleGroupWasRejected) ApplyClashReject(cfg, clash);
                    }
                    else
                    {
                        HostsSyncResult hostsRes;
                        string unlockErr;
                        if (!TryCommitUnlock(cfg, hasGate, hasManual, requireHostsUnlock, out hostsRes, out unlockErr))
                        {
                            if (singleGroupWasRejected) ApplyClashReject(cfg, clash);
                            lock (gate)
                            {
                                if (hostsRes != null)
                                {
                                    if (hostsRes.Ok)
                                        state.HostsBlackholeActive = hostsRes.AppliedLock;
                                    else if (hostsRes.AppliedLock)
                                        state.HostsBlackholeActive = true;
                                    state.HostsSyncDetail = hostsRes.Detail;
                                }
                                state.ConsecutiveRecoverySuccesses = 0;
                                lastRecoverySuccessUtc = DateTime.MinValue;
                            }
                            failMessage = unlockErr;
                        }
                        else
                        {
                            lock (gate)
                            {
                                stateVersion++;
                                state.Locked = false;
                                state.LockReasonCode = null;
                                state.LockReason = null;
                                state.LockedAtUtc = null;
                                state.ConsecutiveProbeFailures = 0;
                                state.ConsecutiveRecoverySuccesses = 0;
                                state.AutoUnlockStatus = null;
                                state.LastObservedExitIp = probe.ExitIp;
                                state.LastLatencyMs = probe.LatencyMs;
                                state.LastProbeUtc = utcNow.ToString("o");
                                state.LastProbeError = null;
                                state.PendingWarning = null;
                                if (hasGate && hasManual) state.GateCurrentTarget = cfg.ManualGroupName;
                                state.ManualCurrentNode = clash.ManualCurrentNode;
                                state.EffectivePort = effectivePort;
                                state.HostsBlackholeActive = false;
                                state.HostsSyncDetail = hostsRes != null ? hostsRes.Detail : state.HostsSyncDetail;
                                lastProbeAttemptUtc = utcNow;
                                lastRecoveryProbeUtc = DateTime.MinValue;
                                lastRecoverySuccessUtc = DateTime.MinValue;
                                alertPendingForCurrentLock = false;
                                string nodeLabel = string.IsNullOrWhiteSpace(clash.ManualCurrentNode) ? "当前代理" : ("节点「" + clash.ManualCurrentNode + "」");
                                AddEvent("unlock", "VERIFIED_UNLOCK",
                                    "核验通过并恢复放行：" + nodeLabel + "，出口 IP " + probe.ExitIp + "（" + probe.LatencyMs + " ms）。", utcNow);
                                logSink("NETWORK-GUARD UNLOCKED ip=" + probe.ExitIp + " node=" + clash.ManualCurrentNode);
                                SaveState();
                                snapshot = Clone(state);
                            }
                        }
                    }
                }
            }

            if (failMessage != null)
                return FailUnlock(failMessage);

            RaiseStateChanged(snapshot);
            return new NetworkGuardActionResult
            {
                Ok = true,
                Message = "核验通过：出口 IP " + probe.ExitIp + "（" + probe.LatencyMs + " ms），已恢复 Claude / Anthropic 放行。",
                State = snapshot
            };
        }

        public NetworkGuardActionResult CalibrateBaseline(bool enableAfterCalibrate = false)
        {
            DateTime utcNow = DateTime.UtcNow;
            NetworkGuardConfig cfg;
            lock (gate) cfg = Clone(config);
            ClashSnapshot clash = platform.ReadClashSnapshot(cfg);
            if (!clash.Reachable)
                return FailUnlock("无法标定：未检测到运行中的 Clash / Mihomo 核心（" + (clash.Error ?? "请先启动 Clash") + "）。");

            string targetGroup = cfg.ManualGroupName;
            string currentNode = clash.ManualCurrentNode;
            if (string.IsNullOrWhiteSpace(targetGroup) || !clash.ManualGroupPresent)
            {
                ClashProxyGroup guessed = GuessBestManualGroup(clash.SelectorGroups, cfg);
                if (guessed == null)
                    return FailUnlock("无法自动识别代理组：请点击「配置节点与规则」手动选择你的 Clash 代理组。");
                targetGroup = guessed.Name;
                currentNode = guessed.Now;
            }

            if (ClaudeTrafficMatcher.IsForbiddenNodeName(currentNode, cfg))
                return FailUnlock("无法标定：代理组「" + targetGroup + "」当前选中「" + (currentNode ?? "空") + "」，请先在 Clash 中切换到你的目标节点。");

            int port = clash.MixedPort > 0 ? clash.MixedPort : cfg.ExpectedPort;
            if (port <= 0)
                return FailUnlock("无法标定：未获取到有效的 Clash 代理端口。");

            PortOwnerSnapshot portOwner = platform.CheckPortOwner(port);
            ExitProbeResult probe = platform.ProbeExitIp(port, cfg.ProbeTimeoutMs);
            if (!probe.Ok)
                return FailUnlock("无法标定：经端口 " + port + " 探测出口 IP 失败（" + probe.Error + "）。");

            NetworkGuardState snapshot;
            lock (mutationGate)
            {
                lock (gate)
                {
                    stateVersion++;
                    config.ManualGroupName = targetGroup;
                    config.LockedNodeName = currentNode;
                    config.LockedExitIp = probe.ExitIp;
                    if (config.ExpectedPort <= 0 && port > 0) config.ExpectedPort = port;
                    if (string.IsNullOrWhiteSpace(config.ExpectedProcess) && portOwner.Listening && !string.IsNullOrWhiteSpace(portOwner.ProcessName))
                        config.ExpectedProcess = portOwner.ProcessName;
                    if (enableAfterCalibrate) config.Enabled = true;
                    config.Normalize();
                    SaveConfig();

                    state.ConsecutiveRecoverySuccesses = 0;
                    lastRecoveryProbeUtc = DateTime.MinValue;
                    lastRecoverySuccessUtc = DateTime.MinValue;
                    state.EffectivePort = port;
                    state.PortOwnerName = portOwner.Listening ? portOwner.ProcessName : state.PortOwnerName;
                    state.PortOwnerPid = portOwner.Pid;
                    state.PortMismatch = false;
                    state.ManualGroupPresent = true;
                    state.ManualCurrentNode = currentNode;
                    state.LastObservedExitIp = probe.ExitIp;
                    state.LastLatencyMs = probe.LatencyMs;
                    state.LastProbeUtc = utcNow.ToString("o");
                    state.LastProbeError = null;
                    AddEvent("info", "CALIBRATED", "已将锁定基准更新为代理组「" + config.ManualGroupName + "」→ 节点「" + config.LockedNodeName + "」，出口 IP " + config.LockedExitIp + "。", utcNow);
                    logSink("NETWORK-GUARD CALIBRATED group=" + config.ManualGroupName + " node=" + config.LockedNodeName + " ip=" + config.LockedExitIp);
                    SaveState();
                    snapshot = Clone(state);
                }
            }
            RaiseStateChanged(snapshot);
            return new NetworkGuardActionResult
            {
                Ok = true,
                Message = "已绑定基准：代理组「" + targetGroup + "」→ 节点「" + currentNode + "」，出口 IP " + probe.ExitIp + "（端口 " + port + "）。",
                State = snapshot
            };
        }

        internal static ClashProxyGroup GuessBestManualGroup(List<ClashProxyGroup> groups, NetworkGuardConfig cfg)
        {
            if (groups == null || groups.Count == 0) return null;
            var byName = new Dictionary<string, ClashProxyGroup>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < groups.Count; i++)
            {
                if (!string.IsNullOrWhiteSpace(groups[i].Name) && !byName.ContainsKey(groups[i].Name))
                    byName[groups[i].Name] = groups[i];
            }

            Func<ClashProxyGroup, ClashProxyGroup> resolveLeaf = start =>
            {
                ClashProxyGroup cur = start;
                var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int hop = 0; hop < 4 && cur != null; hop++)
                {
                    if (!visited.Add(cur.Name ?? string.Empty)) break;
                    ClashProxyGroup next;
                    if (!string.IsNullOrWhiteSpace(cur.Now) && byName.TryGetValue(cur.Now, out next))
                        cur = next;
                    else
                        break;
                }
                return cur;
            };

            string[] preferredKeywords = { "claude", "anthropic", "ai", "手动选择", "节点选择", "proxy", "select", "manual" };
            for (int k = 0; k < preferredKeywords.Length; k++)
            {
                string kw = preferredKeywords[k];
                ClashProxyGroup match = groups.FirstOrDefault(g =>
                    !string.IsNullOrWhiteSpace(g.Name) &&
                    g.Name.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0 &&
                    !ClaudeTrafficMatcher.IsForbiddenNodeName(g.Now, cfg));
                if (match != null)
                {
                    ClashProxyGroup leaf = resolveLeaf(match);
                    if (leaf != null && !ClaudeTrafficMatcher.IsForbiddenNodeName(leaf.Now, cfg))
                        return leaf;
                }
            }
            ClashProxyGroup fallback = groups.FirstOrDefault(g =>
                !ClaudeTrafficMatcher.IsForbiddenNodeName(g.Now, cfg) && !byName.ContainsKey(g.Now ?? string.Empty));
            return fallback ?? groups.FirstOrDefault(g => !ClaudeTrafficMatcher.IsForbiddenNodeName(g.Now, cfg)) ?? groups[0];
        }

        public bool ConsumePendingAlert()
        {
            lock (gate)
            {
                if (!alertPendingForCurrentLock) return false;
                alertPendingForCurrentLock = false;
                return true;
            }
        }

        NetworkGuardActionResult FailUnlock(string message)
        {
            NetworkGuardState snapshot;
            lock (gate)
            {
                AddEvent("warn", "UNLOCK_REFUSED", message, DateTime.UtcNow);
                SaveState();
                snapshot = Clone(state);
            }
            RaiseStateChanged(snapshot);
            return new NetworkGuardActionResult { Ok = false, Message = message, State = snapshot };
        }

        internal static bool IsExpectedProxyProcess(string actualName, string expectedName)
        {
            if (string.IsNullOrWhiteSpace(actualName)) return false;
            string a = actualName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? actualName.Substring(0, actualName.Length - 4) : actualName;
            if (!string.IsNullOrWhiteSpace(expectedName))
            {
                string e = expectedName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? expectedName.Substring(0, expectedName.Length - 4) : expectedName;
                return string.Equals(a, e, StringComparison.OrdinalIgnoreCase);
            }
            string lower = a.ToLowerInvariant();
            return lower.Contains("mihomo") || lower.Contains("clash") || lower.Contains("sing-box");
        }

        void AddEvent(string level, string code, string message, DateTime utcNow)
        {
            if (state.Events == null) state.Events = new List<NetworkGuardEvent>();
            state.Events.Insert(0, new NetworkGuardEvent
            {
                TimeUtc = utcNow.ToString("o"),
                Level = level,
                Code = code,
                Message = message
            });
            if (state.Events.Count > MaxEvents)
                state.Events.RemoveRange(MaxEvents, state.Events.Count - MaxEvents);
        }

        void RaiseStateChanged(NetworkGuardState snapshot)
        {
            var handler = StateChanged;
            if (handler != null) handler(snapshot);
        }

        NetworkGuardConfig LoadConfig()
        {
            try
            {
                if (File.Exists(configPath))
                {
                    var loaded = json.Deserialize<NetworkGuardConfig>(File.ReadAllText(configPath, Encoding.UTF8));
                    if (loaded != null)
                    {
                        loaded.Normalize();
                        return loaded;
                    }
                }
            }
            catch { }
            var fresh = new NetworkGuardConfig();
            fresh.Normalize();
            return fresh;
        }

        NetworkGuardState LoadState()
        {
            try
            {
                if (File.Exists(statePath))
                {
                    var loaded = json.Deserialize<NetworkGuardState>(File.ReadAllText(statePath, Encoding.UTF8));
                    if (loaded != null)
                    {
                        loaded.ConsecutiveRecoverySuccesses = 0;
                        loaded.AutoUnlockStatus = loaded.Locked
                            ? (config.Enabled && config.HasBaseline() && config.AutoUnlockEnabled && IsAutoUnlockEligibleReason(loaded.LockReasonCode)
                                ? "自动解锁待命：重连后将重新核验固定节点与网络稳定性。"
                                : BuildInactiveAutoUnlockStatus(config, loaded.LockReasonCode))
                            : null;
                        return loaded;
                    }
                }
            }
            catch { }
            return new NetworkGuardState();
        }

        void SaveConfig()
        {
            try { Directory.CreateDirectory(stateDir); WriteAtomic(configPath, json.Serialize(config)); }
            catch { }
        }

        void SaveState()
        {
            try { Directory.CreateDirectory(stateDir); WriteAtomic(statePath, json.Serialize(state)); }
            catch { }
        }

        static void WriteAtomic(string path, string content)
        {
            string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(tmp, content, new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }

        T Clone<T>(T value)
        {
            return json.Deserialize<T>(json.Serialize(value));
        }
    }
}
