using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace ClaudeAccountSync
{
    static class NetworkGuardTests
    {
        // RFC 5737 documentation-only IP addresses and synthetic node names.
        const string FixtureExitIp = "198.51.100.10";
        const string DriftExitIp = "203.0.113.55";
        const string FixtureNode = "Fixture-Static-01";
        const string FixtureRelayNode = "Fixture-Relay-01";
        const string FixtureManualGroup = "Proxy";
        const string FixtureGateGroup = "ClaudeGuard";
        const int FixturePort = 7897;

        sealed class FakePlatform : INetworkGuardPlatform
        {
            public PortOwnerSnapshot PortMain = new PortOwnerSnapshot { Listening = true, Port = FixturePort, Pid = 100, ProcessName = "verge-mihomo" };
            public PortOwnerSnapshot PortOther = new PortOwnerSnapshot { Listening = false, Port = 7890 };
            public ClashSnapshot Clash = new ClashSnapshot
            {
                Reachable = true,
                ControllerEndpoint = @"\\.\pipe\verge-mihomo-fixture",
                Mode = "rule",
                MixedPort = FixturePort,
                GateGroupPresent = true,
                GateCurrentTarget = FixtureManualGroup,
                ManualGroupPresent = true,
                ManualCurrentNode = FixtureNode,
                ManualGroupHasReject = true,
                SelectorGroups = new List<ClashProxyGroup>
                {
                    new ClashProxyGroup { Name = FixtureManualGroup, Type = "Selector", Now = FixtureNode, All = new[] { FixtureNode, "自动选择", "REJECT" } },
                    new ClashProxyGroup { Name = FixtureGateGroup, Type = "Selector", Now = FixtureManualGroup, All = new[] { FixtureManualGroup, "REJECT" } }
                },
                Connections = new List<ClashConnectionInfo>()
            };
            public ExitProbeResult Probe = new ExitProbeResult { Ok = true, ExitIp = FixtureExitIp, LatencyMs = 42, Endpoint = "https://api.ipify.org" };
            public SystemHardeningSummary Hardening = new SystemHardeningSummary { EdgeDnsHardened = true, FirefoxPolicyLocked = true, HostsTaskReady = true };
            public StartupGuardSnapshot Startup = new StartupGuardSnapshot
            {
                CoworkServicePresent = true,
                CoworkServiceStartType = 4,
                CoworkServiceDisabled = true,
                ClaudeStartupPresent = true,
                ClaudeStartupState = 1,
                ClaudeStartupLocked = true,
                AllDisabled = true,
                Summary = "CoworkVMService 已禁用 · ClaudeStartup 已锁死",
                Detail = "CoworkVMService 服务：已禁用 (DISABLED)\r\nMSIX ClaudeStartup：已锁死禁用 (State=1)"
            };
            public List<string> SelectionCalls = new List<string>();
            public List<string> ClosedIds = new List<string>();
            public List<bool> HostsCalls = new List<bool>();
            public bool LastStartupEnforceFlag;
            public int ProbeCalls;
            public bool FailNextGateUnlock;
            public bool FailNextHostsUnlock;
            public Action OnProbe;

            public PortOwnerSnapshot CheckPortOwner(int port) { return port == PortMain.Port ? PortMain : PortOther; }
            public ClashSnapshot ReadClashSnapshot(NetworkGuardConfig config) { return Clash; }
            public bool SetProxySelection(NetworkGuardConfig config, string groupName, string targetName, out string error)
            {
                error = null;
                SelectionCalls.Add(groupName + "=" + targetName);
                if (FailNextGateUnlock && groupName == config.GateGroupName && !string.Equals(targetName, "REJECT", StringComparison.OrdinalIgnoreCase))
                {
                    FailNextGateUnlock = false;
                    error = "mock gate switch failed";
                    return false;
                }
                if (groupName == config.GateGroupName) Clash.GateCurrentTarget = targetName;
                if (groupName == config.ManualGroupName) Clash.ManualCurrentNode = targetName;
                return true;
            }
            public int CloseConnections(NetworkGuardConfig config, IEnumerable<string> connectionIds)
            {
                int n = 0;
                foreach (string id in connectionIds) { ClosedIds.Add(id); n++; }
                Clash.Connections.RemoveAll(c => ClosedIds.Contains(c.Id));
                return n;
            }
            public ExitProbeResult ProbeExitIp(int proxyPort, int timeoutMs)
            {
                ProbeCalls++;
                if (OnProbe != null) OnProbe();
                return Probe;
            }
            public HostsSyncResult SyncHostsBlackhole(bool locked, string stateDir)
            {
                HostsCalls.Add(locked);
                if (!locked && FailNextHostsUnlock)
                {
                    FailNextHostsUnlock = false;
                    return new HostsSyncResult { Ok = false, AppliedLock = true, Detail = "mock hosts unlock failed" };
                }
                return new HostsSyncResult { Ok = true, AppliedLock = locked, Detail = locked ? "LOCKED" : "UNLOCKED" };
            }
            public SystemHardeningSummary ReadSystemHardening(int effectivePort) { return Hardening; }
            public StartupGuardSnapshot InspectAndEnforceStartupGuard(bool enforceUserLevel)
            {
                LastStartupEnforceFlag = enforceUserLevel;
                return Startup;
            }
        }

        static NetworkGuardConfig DualGroupConfig()
        {
            return new NetworkGuardConfig
            {
                Enabled = true,
                ExpectedPort = FixturePort,
                ExpectedProcess = "verge-mihomo",
                GateGroupName = FixtureGateGroup,
                ManualGroupName = FixtureManualGroup,
                LockedNodeName = FixtureNode,
                LockedExitIp = FixtureExitIp,
                StrictNodeLock = true,
                StrictIpLock = true,
                RequireRuleMode = true,
                MaxConsecutiveFlapFailures = 2
            };
        }

        static NetworkGuardConfig SingleGroupConfig()
        {
            return new NetworkGuardConfig
            {
                Enabled = true,
                ExpectedPort = 0, // auto-follow Clash mixed-port
                ExpectedProcess = "", // auto-accept Clash/Mihomo core names
                GateGroupName = "", // single-group mode (no custom gate group required)
                ManualGroupName = FixtureManualGroup,
                LockedNodeName = FixtureNode,
                LockedExitIp = FixtureExitIp,
                StrictNodeLock = true,
                StrictIpLock = true,
                RequireRuleMode = true,
                MaxConsecutiveFlapFailures = 2
            };
        }

        static int count;
        static void Check(bool cond, string name)
        {
            if (!cond) throw new Exception("FAIL (NetworkGuard): " + name);
            Console.WriteLine("PASS: " + name);
            count++;
        }

        public static int Run(string root)
        {
            count = 0;
            Directory.CreateDirectory(root);

            // 1. Host, process, loopback controller & startup self-ignore matching
            foreach (string h in new[] { "claude.ai", "api.claude.ai", "anthropic.com", "api.anthropic.com", "docs.anthropic.com", "code.claude.com", "clau.de", "a.claudeusercontent.com", "claude.gg", "servd-anthropic-website.b-cdn.net", "statsig.anthropic.com" })
                Check(ClaudeTrafficMatcher.IsClaudeHost(h), "matches Claude/Anthropic host: " + h);
            foreach (string h in new[] { "google.com", "github.com", "openai.com", "example.test", "example.org" })
                Check(!ClaudeTrafficMatcher.IsClaudeHost(h), "does not misclassify non-Claude host: " + h);
            Check(ClaudeTrafficMatcher.IsClaudeProcess("Claude.exe", null), "matches Claude Desktop process");
            Check(ClaudeTrafficMatcher.IsClaudeProcess("claude.exe", null), "matches Claude Code process");
            Check(ClaudeTrafficMatcher.IsClaudeProcess("helper.exe", @"C:\Program Files\WindowsApps\Claude_1.0.0.0_x64__fixture\app\helper.exe"), "matches WindowsApps Claude helper path");
            Check(ClaudeTrafficMatcher.IsClaudeProcess("node.exe", @"C:\Users\u\AppData\Local\Claude-Data\claude_fixture\claude-code\2.0.0\claude.exe"), "matches Claude-Data path");
            Check(!ClaudeTrafficMatcher.IsClaudeProcess("msedge.exe", @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"), "does not mark Edge itself as Claude-only process");

            Check(MihomoApiClient.IsSafeLoopbackUrl("http://127.0.0.1:9090"), "accepts loopback IPv4 controller URL");
            Check(MihomoApiClient.IsSafeLoopbackUrl("http://localhost:9097"), "accepts localhost controller URL");
            Check(!MihomoApiClient.IsSafeLoopbackUrl("http://198.51.100.1:9090"), "rejects remote IP controller URL");
            Check(!MihomoApiClient.IsSafeLoopbackUrl("https://example.test:9090"), "rejects non-loopback HTTPS URL");
            Check(!MihomoApiClient.IsSafeLoopbackUrl("http://user:pass@127.0.0.1:9090"), "rejects URL with userinfo");

            Check(NetworkGuardService.IsExpectedProxyProcess("verge-mihomo", ""), "auto-accepts verge-mihomo process");
            Check(NetworkGuardService.IsExpectedProxyProcess("mihomo.exe", ""), "auto-accepts mihomo.exe process");
            Check(NetworkGuardService.IsExpectedProxyProcess("clash-meta", ""), "auto-accepts clash-meta process");
            Check(!NetworkGuardService.IsExpectedProxyProcess("python", ""), "rejects unrelated process when auto-matching");
            Check(NetworkGuardService.IsExpectedProxyProcess("custom-proxy", "custom-proxy.exe"), "accepts user-configured proxy process");

            Check(!WindowsNetworkGuardPlatform.IsForeignClaudeStartupEntry("claude-switch", @"C:\tools\claude-switch.exe --background"),
                "startup guard never treats claude-switch itself as a foreign Claude autostart entry");
            Check(WindowsNetworkGuardPlatform.IsForeignClaudeStartupEntry("ClaudeDesktop", @"C:\Users\u\AppData\Local\AnthropicClaude\Claude.exe"),
                "startup guard detects external Claude autostart entry");

            // 2. Chunked HTTP over Named Pipe decoder
            string chunkedBody = "5\r\nhello\r\n9\r\n, 世界!\r\n0\r\n\r\n";
            byte[] rawHttp = Encoding.UTF8.GetBytes("HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\n" + chunkedBody);
            MihomoPipeHttp.HttpResult parsed = MihomoPipeHttp.ParseHttpResponse(rawHttp);
            Check(parsed.StatusCode == 200 && parsed.Body == "hello, 世界!", "decodes UTF-8 chunked Mihomo pipe response");

            // 3. Default unconfigured state is safe & passive (never locks down fresh users)
            DateTime t0 = new DateTime(2026, 12, 1, 15, 0, 0, DateTimeKind.Utc);
            var pFresh = new FakePlatform();
            pFresh.Clash.Reachable = false;
            var svcFresh = new NetworkGuardService(Path.Combine(root, "fresh-default"), null, pFresh);
            Check(!svcFresh.GetConfig().Enabled && !svcFresh.GetConfig().HasBaseline(), "default config starts disabled and without personal baseline");
            NetworkGuardState stFresh = svcFresh.Evaluate(false, t0);
            Check(!stFresh.Locked && !pFresh.LastStartupEnforceFlag, "unconfigured fresh run stays unlocked and inspects startup read-only");
            Check(!svcFresh.SetEnabled(true).Ok, "refuses enabling auto-lock before any node baseline is configured");

            // 4. Connection compliance (dual-group, single-group, dialer-proxy & custom forbidden list)
            NetworkGuardConfig dualCfg = DualGroupConfig();
            Check(ClaudeTrafficMatcher.IsConnectionCompliant(new ClashConnectionInfo
            {
                Id = "c1", Host = "claude.ai", Chains = new[] { FixtureRelayNode, FixtureNode, FixtureManualGroup, FixtureGateGroup }
            }, dualCfg), "accepts Claude connection traversing locked node via dialer-proxy and gate group");
            Check(!ClaudeTrafficMatcher.IsConnectionCompliant(new ClashConnectionInfo
            {
                Id = "c2", Host = "api.anthropic.com", Chains = new[] { "DIRECT" }
            }, dualCfg), "rejects DIRECT Claude connection");
            Check(!ClaudeTrafficMatcher.IsConnectionCompliant(new ClashConnectionInfo
            {
                Id = "c3", Host = "claude.ai", Chains = new[] { "Fixture-Other-Node", "OtherGroup" }
            }, dualCfg), "rejects Claude connection routed outside locked group and node");
            Check(!ClaudeTrafficMatcher.IsConnectionCompliant(new ClashConnectionInfo
            {
                Id = "c4", Process = "claude.exe", Host = "example.test", Chains = new[] { "Fixture-Auto-Node", "自动选择", FixtureManualGroup }
            }, dualCfg), "rejects claude.exe connection routed through 自动选择");
            NetworkGuardConfig singleCfg = SingleGroupConfig();
            Check(ClaudeTrafficMatcher.IsConnectionCompliant(new ClashConnectionInfo
            {
                Id = "c5", Host = "claude.ai", Chains = new[] { FixtureNode, FixtureManualGroup }
            }, singleCfg), "single-group config accepts Claude connection through user proxy group without a separate gate group");

            // 5. Healthy baseline & two-strike fluctuation lock + reload persistence + verified unlock (dual-group)
            var p1 = new FakePlatform();
            var svc1 = new NetworkGuardService(Path.Combine(root, "healthy"), null, p1);
            Check(svc1.UpdateConfig(DualGroupConfig()).Ok, "saves dual-group baseline configuration");
            NetworkGuardState st = svc1.Evaluate(true, t0);
            Check(!st.Locked && st.LastObservedExitIp == FixtureExitIp && st.ConsecutiveProbeFailures == 0, "healthy baseline stays unlocked");

            p1.Probe = new ExitProbeResult { Ok = false, Error = "timeout" };
            st = svc1.Evaluate(true, t0.AddSeconds(16));
            Check(!st.Locked && st.ConsecutiveProbeFailures == 1 && !string.IsNullOrEmpty(st.PendingWarning), "single probe failure enters fast-recheck warning");
            st = svc1.Evaluate(false, t0.AddSeconds(20));
            Check(st.Locked && st.LockReasonCode == "NETWORK_FLUCTUATION" && p1.Clash.GateCurrentTarget == "REJECT" && p1.HostsCalls.Last() == true,
                "two consecutive probe failures lock down and activate hosts blackhole");

            p1.Clash.GateCurrentTarget = FixtureManualGroup;
            p1.Clash.Connections.Add(new ClashConnectionInfo { Id = "leak-1", Host = "claude.ai", Chains = new[] { FixtureNode, FixtureManualGroup } });
            var svc1Reload = new NetworkGuardService(Path.Combine(root, "healthy"), null, p1);
            st = svc1Reload.Evaluate(false, t0.AddSeconds(25));
            Check(st.Locked && p1.Clash.GateCurrentTarget == "REJECT" && p1.ClosedIds.Contains("leak-1"),
                "persisted lock survives restart, snaps gate back to REJECT and kills active Claude connections");

            NetworkGuardActionResult uFail = svc1Reload.VerifyAndUnlock(false);
            Check(!uFail.Ok && uFail.State.Locked, "unlock refused while exit proxy still failing");
            p1.Probe = new ExitProbeResult { Ok = true, ExitIp = FixtureExitIp, LatencyMs = 35 };
            NetworkGuardActionResult uOk = svc1Reload.VerifyAndUnlock(false);
            Check(uOk.Ok && !uOk.State.Locked && p1.Clash.GateCurrentTarget == FixtureManualGroup && p1.HostsCalls.Last() == false,
                "unlock verifies exit IP, restores gate group and clears hosts blackhole");

            // 6. Single-group mode (most users' Clash setup without a custom gate group)
            var pSingle = new FakePlatform();
            pSingle.Clash.GateGroupPresent = false;
            pSingle.Clash.GateCurrentTarget = null;
            var svcSingle = new NetworkGuardService(Path.Combine(root, "single-group"), null, pSingle);
            Check(svcSingle.UpdateConfig(SingleGroupConfig()).Ok, "saves single-group config cleanly");
            st = svcSingle.Evaluate(true, t0);
            Check(!st.Locked && st.EffectivePort == FixturePort, "single-group config auto-follows Clash mixed-port and stays healthy");
            pSingle.Probe = new ExitProbeResult { Ok = true, ExitIp = DriftExitIp, LatencyMs = 50 };
            st = svcSingle.Evaluate(true, t0.AddSeconds(16));
            Check(st.Locked && st.LockReasonCode == "EXIT_IP_CHANGED" && pSingle.Clash.ManualCurrentNode == "REJECT",
                "single-group lockdown switches user proxy group directly to REJECT on IP drift");
            // While exit IP is still drifted, unlock attempt must re-apply REJECT and fail closed.
            NetworkGuardActionResult sFail = svcSingle.VerifyAndUnlock(false);
            Check(!sFail.Ok && sFail.State.Locked && pSingle.Clash.ManualCurrentNode == "REJECT",
                "single-group failed unlock re-applies REJECT so traffic cannot leak");
            // Once exit IP matches again, unlock restores the locked node and unlocks.
            pSingle.Probe = new ExitProbeResult { Ok = true, ExitIp = FixtureExitIp, LatencyMs = 30 };
            NetworkGuardActionResult sOk = svcSingle.VerifyAndUnlock(false);
            Check(sOk.Ok && !sOk.State.Locked && pSingle.Clash.ManualCurrentNode == FixtureNode,
                "single-group unlock restores locked node and verifies exit IP");

            // 7. Auto-calibration for arbitrary users' Clash groups
            var pCal = new FakePlatform();
            pCal.Clash.GateGroupPresent = false;
            var svcCal = new NetworkGuardService(Path.Combine(root, "calibrate"), null, pCal);
            NetworkGuardActionResult calRes = svcCal.CalibrateBaseline(true);
            NetworkGuardConfig calCfg = svcCal.GetConfig();
            Check(calRes.Ok && calCfg.Enabled && calCfg.ManualGroupName == FixtureManualGroup &&
                calCfg.LockedNodeName == FixtureNode && calCfg.LockedExitIp == FixtureExitIp &&
                calCfg.ExpectedPort == FixturePort && calCfg.ExpectedProcess == "verge-mihomo",
                "CalibrateBaseline auto-detects user proxy group, node, exit IP, port and process");

            // 8. Reject non-loopback controller URL in UpdateConfig
            NetworkGuardConfig badUrlCfg = SingleGroupConfig();
            badUrlCfg.ControllerUrl = "http://198.51.100.99:9090";
            Check(!svcCal.UpdateConfig(badUrlCfg).Ok, "UpdateConfig refuses remote controller URL");

            // 9. Exit IP drift locks immediately on first observation (zero tolerance)
            var p2 = new FakePlatform();
            p2.Probe = new ExitProbeResult { Ok = true, ExitIp = DriftExitIp, LatencyMs = 50 };
            var svc2 = new NetworkGuardService(Path.Combine(root, "ip-drift"), null, p2);
            svc2.UpdateConfig(DualGroupConfig());
            bool alerted = false;
            svc2.LockdownTriggered += _ => alerted = true;
            st = svc2.Evaluate(true, t0);
            Check(st.Locked && st.LockReasonCode == "EXIT_IP_CHANGED" && alerted, "exit IP drift locks immediately with alert");

            // 10. Manual node drift locks immediately and auto-restore unlock recovers it
            var p3 = new FakePlatform();
            p3.Clash.ManualCurrentNode = "自动选择";
            var svc3 = new NetworkGuardService(Path.Combine(root, "node-drift"), null, p3);
            svc3.UpdateConfig(DualGroupConfig());
            st = svc3.Evaluate(false, t0);
            Check(st.Locked && st.LockReasonCode == "NODE_FORBIDDEN", "switching proxy group to 自动选择 locks immediately");
            NetworkGuardActionResult restoreUnlock = svc3.VerifyAndUnlock(true);
            Check(restoreUnlock.Ok && !restoreUnlock.State.Locked && p3.Clash.ManualCurrentNode == FixtureNode,
                "auto-restore unlock switches proxy group back to locked node and unlocks");

            // 11. Non-compliant active connection triggers immediate lockdown and gets killed
            var p4 = new FakePlatform();
            p4.Clash.Connections.Add(new ClashConnectionInfo { Id = "bad-conn", Host = "api.anthropic.com", Chains = new[] { "DIRECT" } });
            var svc4 = new NetworkGuardService(Path.Combine(root, "rule-violation"), null, p4);
            svc4.UpdateConfig(DualGroupConfig());
            st = svc4.Evaluate(false, t0);
            Check(st.Locked && st.LockReasonCode == "RULE_VIOLATION" && p4.ClosedIds.Contains("bad-conn"),
                "direct Claude connection triggers immediate lockdown and kill");

            // 12. Clash unreachable triggers immediate lockdown + hosts blackhole
            var p5 = new FakePlatform();
            p5.Clash.Reachable = false;
            p5.Clash.Error = "pipe gone";
            var svc5 = new NetworkGuardService(Path.Combine(root, "clash-down"), null, p5);
            svc5.UpdateConfig(DualGroupConfig());
            st = svc5.Evaluate(false, t0);
            Check(st.Locked && st.LockReasonCode == "CLASH_DOWN" && p5.HostsCalls.Last() == true,
                "Clash outage locks down and activates hosts blackhole");

            // 13. Startup guard risk detection, alert & recovery
            var p6 = new FakePlatform();
            p6.Startup = new StartupGuardSnapshot
            {
                CoworkServicePresent = true,
                CoworkServiceStartType = 2,
                CoworkServiceDisabled = false,
                ClaudeStartupPresent = true,
                ClaudeStartupState = 1,
                ClaudeStartupLocked = true,
                NeedsElevation = true,
                AllDisabled = false,
                AutoFixedItems = new List<string> { "MSIX ClaudeStartup（原 State=2 → 已锁死为 1/DisabledByUser）" },
                Summary = "检测到自启风险：CoworkVMService=AUTO_START(2)",
                Detail = "CoworkVMService 服务未禁用"
            };
            var svc6 = new NetworkGuardService(Path.Combine(root, "startup-risk"), null, p6);
            NetworkGuardConfig startupCfg = DualGroupConfig();
            startupCfg.AutoEnforceStartupGuard = true;
            svc6.UpdateConfig(startupCfg);
            int startupAlerts = 0;
            svc6.StartupGuardRiskDetected += _ => startupAlerts++;
            st = svc6.Evaluate(true, t0);
            Check(!st.Locked && p6.LastStartupEnforceFlag && st.StartupGuardRisk && st.StartupGuardNeedsElevation && startupAlerts == 1 &&
                st.Events.Any(e => e.Code == "STARTUP_AUTO_BLOCKED") && st.Events.Any(e => e.Code == "STARTUP_RISK"),
                "startup guard flags CoworkVMService AUTO_START risk, enforces user-level when enabled, and fires alert");

            p6.Startup = new StartupGuardSnapshot
            {
                CoworkServicePresent = true,
                CoworkServiceStartType = 4,
                CoworkServiceDisabled = true,
                ClaudeStartupPresent = true,
                ClaudeStartupState = 1,
                ClaudeStartupLocked = true,
                AllDisabled = true,
                Summary = "CoworkVMService 已禁用 · ClaudeStartup 已锁死"
            };
            st = svc6.Evaluate(true, t0.AddSeconds(5));
            Check(!st.StartupGuardRisk && st.CoworkServiceDisabled && st.Events.Any(e => e.Code == "STARTUP_SECURED"),
                "startup guard clears risk and logs STARTUP_SECURED after CoworkVMService is disabled");

            // 13b. Option A Auto-unlock: consecutive stable probes, flap/IP reset, node wait, manual exclusion, single-group REJECT boundary, rollback, concurrency & read-only InspectStatus
            var pAuto = new FakePlatform();
            var svcAuto = new NetworkGuardService(Path.Combine(root, "auto-unlock-stable"), null, pAuto);
            svcAuto.UpdateConfig(DualGroupConfig());
            int autoUnlockEvents = 0;
            svcAuto.AutoUnlocked += _ => autoUnlockEvents++;
            pAuto.Probe = new ExitProbeResult { Ok = false, Error = "timeout" };
            svcAuto.Evaluate(true, t0);
            st = svcAuto.Evaluate(false, t0.AddSeconds(4));
            Check(st.Locked && st.LockReasonCode == "NETWORK_FLUCTUATION" && st.ConsecutiveRecoverySuccesses == 0,
                "auto-unlock starts cleanly after fluctuation lockdown");

            pAuto.Probe = new ExitProbeResult { Ok = true, ExitIp = FixtureExitIp, LatencyMs = 45 };
            pAuto.ProbeCalls = 0;
            st = svcAuto.Evaluate(false, t0.AddSeconds(9));
            Check(st.Locked && st.ConsecutiveRecoverySuccesses == 1 && pAuto.ProbeCalls == 1 && !string.IsNullOrEmpty(st.AutoUnlockStatus),
                "first stable recovery probe increments count to 1/3");
            st = svcAuto.Evaluate(false, t0.AddSeconds(11));
            Check(st.Locked && st.ConsecutiveRecoverySuccesses == 1 && pAuto.ProbeCalls == 1,
                "recovery probe respects 5s interval");
            st = svcAuto.Evaluate(false, t0.AddSeconds(14));
            Check(st.Locked && st.ConsecutiveRecoverySuccesses == 2 && pAuto.ProbeCalls == 2,
                "second consecutive stable probe increments count to 2/3");
            pAuto.Probe = new ExitProbeResult { Ok = false, Error = "jitter" };
            st = svcAuto.Evaluate(false, t0.AddSeconds(19));
            Check(st.Locked && st.ConsecutiveRecoverySuccesses == 0, "mid-recovery timeout resets count to 0");
            pAuto.Probe = new ExitProbeResult { Ok = true, ExitIp = FixtureExitIp, LatencyMs = 38 };
            svcAuto.Evaluate(false, t0.AddSeconds(24));
            pAuto.Probe = new ExitProbeResult { Ok = true, ExitIp = DriftExitIp, LatencyMs = 38 };
            st = svcAuto.Evaluate(false, t0.AddSeconds(29));
            Check(st.Locked && st.ConsecutiveRecoverySuccesses == 0, "wrong exit IP during recovery resets count to 0");
            pAuto.Probe = new ExitProbeResult { Ok = true, ExitIp = FixtureExitIp, LatencyMs = 36 };
            svcAuto.Evaluate(false, t0.AddSeconds(34));
            svcAuto.Evaluate(false, t0.AddSeconds(39));
            st = svcAuto.Evaluate(false, t0.AddSeconds(44));
            Check(!st.Locked && st.ConsecutiveRecoverySuccesses == 0 && string.IsNullOrEmpty(st.AutoUnlockStatus) &&
                pAuto.Clash.GateCurrentTarget == FixtureManualGroup && pAuto.HostsCalls.Last() == false &&
                autoUnlockEvents == 1 && st.Events.Any(e => e.Code == "AUTO_UNLOCKED"),
                "third consecutive stable probe auto-unlocks gate, clears hosts blackhole, logs AUTO_UNLOCKED and fires event");

            var pNodeWait = new FakePlatform();
            pNodeWait.Clash.ManualCurrentNode = "Fixture-Other-02";
            var svcNodeWait = new NetworkGuardService(Path.Combine(root, "auto-unlock-node-wait"), null, pNodeWait);
            svcNodeWait.UpdateConfig(DualGroupConfig());
            st = svcNodeWait.Evaluate(false, t0);
            Check(st.Locked && st.LockReasonCode == "NODE_DRIFT", "node drift triggers lockdown");
            pNodeWait.ProbeCalls = 0;
            pNodeWait.SelectionCalls.Clear();
            svcNodeWait.Evaluate(false, t0.AddSeconds(6));
            st = svcNodeWait.Evaluate(false, t0.AddSeconds(12));
            Check(st.Locked && pNodeWait.ProbeCalls == 0 &&
                !pNodeWait.SelectionCalls.Any(c => c.StartsWith(FixtureManualGroup + "=", StringComparison.Ordinal)) &&
                !string.IsNullOrEmpty(st.AutoUnlockStatus) && st.AutoUnlockStatus.IndexOf("固定节点", StringComparison.Ordinal) >= 0,
                "Option A never mutates user proxy group or probes exit IP while away from locked node");
            pNodeWait.Clash.ManualCurrentNode = FixtureNode;
            svcNodeWait.Evaluate(false, t0.AddSeconds(18));
            svcNodeWait.Evaluate(false, t0.AddSeconds(23));
            st = svcNodeWait.Evaluate(false, t0.AddSeconds(28));
            Check(!st.Locked && pNodeWait.Clash.GateCurrentTarget == FixtureManualGroup &&
                !pNodeWait.SelectionCalls.Any(c => c.StartsWith(FixtureManualGroup + "=", StringComparison.Ordinal)),
                "Option A auto-unlocks after user returns to locked node and passes 3 stable probes");

            // Single-group REJECT mode respects Option A: never mutates ManualGroupName away from REJECT
            var pSingleRej = new FakePlatform();
            pSingleRej.Clash.GateGroupPresent = false;
            pSingleRej.Clash.GateCurrentTarget = null;
            var svcSingleRej = new NetworkGuardService(Path.Combine(root, "auto-unlock-single-reject"), null, pSingleRej);
            svcSingleRej.UpdateConfig(SingleGroupConfig());
            pSingleRej.Probe = new ExitProbeResult { Ok = false, Error = "timeout" };
            svcSingleRej.Evaluate(true, t0);
            st = svcSingleRej.Evaluate(false, t0.AddSeconds(4));
            Check(st.Locked && pSingleRej.Clash.ManualCurrentNode == "REJECT", "single-group lockdown sets proxy group to REJECT");
            pSingleRej.Probe = new ExitProbeResult { Ok = true, ExitIp = FixtureExitIp, LatencyMs = 30 };
            pSingleRej.ProbeCalls = 0;
            pSingleRej.SelectionCalls.Clear();
            for (int step = 1; step <= 4; step++)
                st = svcSingleRej.Evaluate(false, t0.AddSeconds(4 + step * 6));
            Check(st.Locked && pSingleRej.Clash.ManualCurrentNode == "REJECT" && pSingleRej.ProbeCalls == 0 &&
                !pSingleRej.SelectionCalls.Any(c => c == FixtureManualGroup + "=" + FixtureNode),
                "single-group REJECT lock stays locked without mutating proxy group under Option A");

            // Manual lock and EXTERNAL_REJECT never auto-unlock
            var pManual = new FakePlatform();
            var svcManual = new NetworkGuardService(Path.Combine(root, "auto-unlock-manual"), null, pManual);
            svcManual.UpdateConfig(DualGroupConfig());
            svcManual.ManualLock("用户手动暂停");
            pManual.ProbeCalls = 0;
            for (int step = 1; step <= 4; step++)
                st = svcManual.Evaluate(false, t0.AddSeconds(step * 6));
            Check(st.Locked && st.LockReasonCode == "MANUAL_LOCK" && pManual.ProbeCalls == 0, "MANUAL_LOCK never auto-unlocks");

            var pExtRej = new FakePlatform();
            pExtRej.Clash.GateCurrentTarget = "REJECT";
            var svcExtRej = new NetworkGuardService(Path.Combine(root, "auto-unlock-ext-reject"), null, pExtRej);
            svcExtRej.UpdateConfig(DualGroupConfig());
            st = svcExtRej.Evaluate(false, t0);
            Check(st.Locked && st.LockReasonCode == "EXTERNAL_REJECT", "external REJECT triggers EXTERNAL_REJECT");
            pExtRej.ProbeCalls = 0;
            for (int step = 1; step <= 4; step++)
                st = svcExtRej.Evaluate(false, t0.AddSeconds(step * 6));
            Check(st.Locked && st.LockReasonCode == "EXTERNAL_REJECT" && pExtRej.ProbeCalls == 0, "EXTERNAL_REJECT never auto-unlocks");

            // Legacy config compatibility, lower-bound clamping, toggle, restart reset & rapid forceExitProbe window
            string legacyDir = Path.Combine(root, "auto-unlock-legacy-cfg");
            Directory.CreateDirectory(legacyDir);
            File.WriteAllText(Path.Combine(legacyDir, "network-guard-config.json"),
                "{\"Enabled\":true,\"ExpectedPort\":7897,\"GateGroupName\":\"ClaudeGuard\",\"ManualGroupName\":\"Proxy\",\"LockedNodeName\":\"Fixture-Static-01\",\"LockedExitIp\":\"198.51.100.10\"}",
                new UTF8Encoding(false));
            var svcLegacy = new NetworkGuardService(legacyDir, null, new FakePlatform());
            NetworkGuardConfig legCfg = svcLegacy.GetConfig();
            Check(legCfg.AutoUnlockEnabled && legCfg.AutoUnlockStableCount == 3 && legCfg.AutoUnlockProbeIntervalSeconds == 5,
                "legacy config JSON defaults safely to AutoUnlockEnabled=true, StableCount=3, Interval=5");

            var pToctou = new FakePlatform();
            var svcToctou = new NetworkGuardService(Path.Combine(root, "auto-unlock-toctou"), null, pToctou);
            svcToctou.UpdateConfig(DualGroupConfig());
            pToctou.Probe = new ExitProbeResult { Ok = false, Error = "timeout" };
            svcToctou.Evaluate(true, t0);
            svcToctou.Evaluate(false, t0.AddSeconds(4));
            pToctou.Probe = new ExitProbeResult { Ok = true, ExitIp = FixtureExitIp, LatencyMs = 35 };
            svcToctou.Evaluate(false, t0.AddSeconds(10));
            svcToctou.Evaluate(false, t0.AddSeconds(15));
            bool drifted = false;
            pToctou.OnProbe = () => { if (!drifted) { drifted = true; pToctou.Clash.ManualCurrentNode = "自动选择"; } };
            st = svcToctou.Evaluate(false, t0.AddSeconds(20));
            Check(st.Locked && pToctou.Clash.GateCurrentTarget == "REJECT" && st.ConsecutiveRecoverySuccesses == 0,
                "3rd recovery probe re-reads Clash snapshot before unlock and aborts on TOCTOU drift");

            // Rollback on gate restore failure & hosts unlock failure + concurrent ManualLock during VerifyAndUnlock
            var pRollback = new FakePlatform();
            var svcRollback = new NetworkGuardService(Path.Combine(root, "auto-unlock-rollback"), null, pRollback);
            svcRollback.UpdateConfig(DualGroupConfig());
            pRollback.Probe = new ExitProbeResult { Ok = false, Error = "timeout" };
            svcRollback.Evaluate(true, t0);
            svcRollback.Evaluate(false, t0.AddSeconds(4));
            pRollback.Probe = new ExitProbeResult { Ok = true, ExitIp = FixtureExitIp, LatencyMs = 35 };
            svcRollback.Evaluate(false, t0.AddSeconds(10));
            svcRollback.Evaluate(false, t0.AddSeconds(15));
            pRollback.FailNextGateUnlock = true;
            pRollback.HostsCalls.Clear();
            st = svcRollback.Evaluate(false, t0.AddSeconds(20));
            Check(st.Locked && st.HostsBlackholeActive && st.ConsecutiveRecoverySuccesses == 0 &&
                pRollback.HostsCalls.Count >= 2 && pRollback.HostsCalls[pRollback.HostsCalls.Count - 2] == false && pRollback.HostsCalls.Last() == true,
                "gate restore failure rolls back hosts blackhole and resets recovery count");
            svcRollback.Evaluate(false, t0.AddSeconds(26));
            svcRollback.Evaluate(false, t0.AddSeconds(31));
            pRollback.FailNextHostsUnlock = true;
            st = svcRollback.Evaluate(false, t0.AddSeconds(36));
            Check(st.Locked && st.HostsBlackholeActive && pRollback.Clash.GateCurrentTarget == "REJECT",
                "hosts unlock failure aborts auto-unlock and keeps gate REJECT");

            var pVerifyRace = new FakePlatform();
            var svcVerifyRace = new NetworkGuardService(Path.Combine(root, "auto-unlock-verify-race"), null, pVerifyRace);
            svcVerifyRace.UpdateConfig(DualGroupConfig());
            svcVerifyRace.ManualLock("初始锁死");
            bool raceLocked = false;
            pVerifyRace.OnProbe = () => { if (!raceLocked) { raceLocked = true; svcVerifyRace.ManualLock("探测期再次手动锁死"); } };
            NetworkGuardActionResult verifyRaceRes = svcVerifyRace.VerifyAndUnlock(false);
            Check(!verifyRaceRes.Ok && svcVerifyRace.GetState().Locked && pVerifyRace.Clash.GateCurrentTarget == "REJECT",
                "VerifyAndUnlock aborts commit when concurrent ManualLock occurs during probe");

            // Read-only InspectStatus never mutates state or unlocks even if StableCount=1
            var pInspect = new FakePlatform();
            string inspectDir = Path.Combine(root, "auto-unlock-inspect");
            var svcInspectSeed = new NetworkGuardService(inspectDir, null, pInspect);
            NetworkGuardConfig cfgOne = DualGroupConfig();
            cfgOne.AutoUnlockStableCount = 1;
            cfgOne.AutoUnlockProbeIntervalSeconds = 1;
            svcInspectSeed.UpdateConfig(cfgOne);
            pInspect.Probe = new ExitProbeResult { Ok = false, Error = "timeout" };
            svcInspectSeed.Evaluate(true, t0);
            svcInspectSeed.Evaluate(false, t0.AddSeconds(4));
            pInspect.Probe = new ExitProbeResult { Ok = true, ExitIp = FixtureExitIp, LatencyMs = 28 };
            pInspect.ProbeCalls = 0;
            pInspect.SelectionCalls.Clear();
            pInspect.HostsCalls.Clear();
            var svcInspectCli = new NetworkGuardService(inspectDir, null, pInspect);
            NetworkGuardState roNoProbe = svcInspectCli.InspectStatus(false);
            NetworkGuardState roWithProbe = svcInspectCli.InspectStatus(true);
            Check(roNoProbe.Locked && roWithProbe.Locked && pInspect.ProbeCalls == 1 && roWithProbe.LastObservedExitIp == FixtureExitIp &&
                pInspect.SelectionCalls.Count == 0 && pInspect.HostsCalls.Count == 0,
                "InspectStatus is strictly read-only and never unlocks or mutates Clash/hosts");

            // 14. UI, Scroll stability, Animation state machine, Settings Dialog, DPI & Alert Dialog checks
            RunUiTests();

            return count;
        }

        static List<Control> AllControls(Control root)
        {
            var list = new List<Control> { root };
            foreach (Control c in root.Controls) list.AddRange(AllControls(c));
            return list;
        }

        static NetworkGuardState SampleGuardState(bool locked, bool portMismatch, bool nodeDrift, int eventCount)
        {
            DateTime now = DateTime.UtcNow;
            var events = new List<NetworkGuardEvent>();
            for (int i = 0; i < eventCount; i++)
            {
                events.Add(new NetworkGuardEvent
                {
                    TimeUtc = now.AddSeconds(-i * 15).ToString("o"),
                    Level = i == 0 && locked ? "lock" : (i % 4 == 0 ? "warn" : (i % 5 == 0 ? "unlock" : "info")),
                    Code = "EV_" + i,
                    Message = "巡检测试记录 #" + i + "：校验 Clash rule 模式、代理组、节点一致性与出口 IP。"
                });
            }
            return new NetworkGuardState
            {
                Locked = locked,
                LockReasonCode = locked ? (nodeDrift ? "NODE_DRIFT" : "EXIT_IP_CHANGED") : null,
                LockReason = locked
                    ? (nodeDrift ? "目标代理组节点发生漂移，已紧急切断连接并锁死。" : "出口 IP 从 " + FixtureExitIp + " 漂移至 " + DriftExitIp + "，已立即暂停锁死 Claude / Anthropic 访问。")
                    : null,
                LockedAtUtc = locked ? now.ToString("o") : null,
                EffectivePort = portMismatch ? 7890 : FixturePort,
                PortOwnerName = "verge-mihomo",
                PortOwnerPid = 4200,
                PortMismatch = portMismatch,
                ClashReachable = true,
                ControllerEndpoint = @"\\.\pipe\verge-mihomo-fixture",
                ClashMode = "rule",
                GateGroupPresent = true,
                GateCurrentTarget = locked ? "REJECT" : FixtureManualGroup,
                ManualGroupPresent = true,
                ManualCurrentNode = nodeDrift ? "自动选择" : FixtureNode,
                ManualGroupHasReject = true,
                LastObservedExitIp = locked && !nodeDrift ? DriftExitIp : FixtureExitIp,
                LastLatencyMs = 42,
                LastAuditUtc = now.ToString("o"),
                ActiveClaudeConnections = locked ? 0 : 2,
                TotalKilledConnections = locked ? 3 : 0,
                EdgeDnsHardened = true,
                FirefoxPolicyLocked = !portMismatch,
                HostsTaskReady = true,
                HostsBlackholeActive = locked,
                Events = events
            };
        }

        sealed class OffscreenScrollHostForm : Form
        {
            protected override bool ShowWithoutActivation { get { return true; } }
            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    cp.ExStyle |= 0x08000000 | 0x00000080; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
                    return cp;
                }
            }
        }

        static void RunUiTests()
        {
            float savedDpi = Theme.Dpi;
            bool savedDark = Theme.Dark;
            try
            {
                // A. Animation state machine
                var anim = new NetworkGuardAnimator();
                anim.SyncState(false, false, true);
                Check(anim.LockProgress == 0f && anim.ImpactRipple == 0f && anim.UnlockRipple == 0f, "animator starts cleanly in unlocked guard state");

                anim.SyncState(true, false, true);
                Check(anim.ImpactRipple > 0f && anim.IsTransitioning, "entering locked state triggers lockdown impact ripple and transition");

                bool reachedMid = false;
                for (int f = 0; f < 30; f++)
                {
                    anim.Step(0.04f);
                    if (anim.LockProgress > 0.2f && anim.LockProgress < 0.85f) reachedMid = true;
                }
                Check(reachedMid && anim.LockProgress == 1f && anim.ImpactRipple == 0f, "lockdown animation smoothly progresses 0->1 and finishes ripple");

                anim.SyncState(false, false, true);
                Check(anim.UnlockRipple > 0f && anim.IsTransitioning, "unlocking triggers recovery ripple and smooth reverse transition");
                for (int f = 0; f < 30; f++) anim.Step(0.04f);
                Check(anim.LockProgress == 0f && anim.UnlockRipple == 0f && anim.FrameCount == 60, "unlock transition returns LockProgress smoothly to 0");

                // B. Scroll stability under repeated periodic ApplyState ticks & no nested scrollbars
                Theme.Init("light");
                Theme.Dpi = 96f;
                var cfg = DualGroupConfig();
                using (var hostForm = new OffscreenScrollHostForm
                {
                    FormBorderStyle = FormBorderStyle.None,
                    ShowInTaskbar = false,
                    Opacity = 0,
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(-20000, -20000),
                    ClientSize = new Size(788, 440),
                    AutoScaleMode = AutoScaleMode.None
                })
                using (var view = new NetworkGuardView { Dock = DockStyle.Fill })
                {
                    hostForm.Controls.Add(view);
                    NetworkGuardState st = SampleGuardState(false, false, false, 20);
                    view.ApplyState(cfg, st, false);
                    hostForm.Show();
                    hostForm.PerformLayout();
                    view.PerformLayout();
                    Application.DoEvents();

                    var descendants = AllControls(view);
                    Check(!descendants.OfType<TextBox>().Any(), "NetworkGuardView eliminates legacy TextBox log control");
                    Check(descendants.OfType<ScrollableControl>().Count(c => !ReferenceEquals(c, view)) == 1, "NetworkGuardView has exactly one scroll container (no nested scroll conflict)");
                    Check(view.ScrollContainer.AutoScroll && view.ScrollContainer.AutoScrollMinSize.Height > view.ScrollContainer.ClientSize.Height,
                        "scroll container exposes vertical scroll extent larger than viewport");

                    view.ScrollContainer.AutoScrollPosition = new Point(0, 260);
                    Application.DoEvents();
                    int beforeScrollY = -view.ScrollContainer.AutoScrollPosition.Y;
                    Check(beforeScrollY >= 200, "scroll container moves to scrolled position (" + beforeScrollY + "px)");

                    for (int tick = 0; tick < 5; tick++)
                    {
                        st.LastLatencyMs = 35 + tick * 4;
                        st.LastAuditUtc = DateTime.UtcNow.AddSeconds(tick * 2).ToString("o");
                        if (tick == 2 || tick == 4)
                        {
                            st.Events.Insert(0, new NetworkGuardEvent
                            {
                                TimeUtc = DateTime.UtcNow.ToString("o"),
                                Level = "info",
                                Code = "TICK_" + tick,
                                Message = "定时巡检新增记录 #" + tick + "：保持原滚动位置不跳回顶部。"
                            });
                        }
                        view.ApplyState(cfg, st, false);
                        Application.DoEvents();
                        int afterScrollY = -view.ScrollContainer.AutoScrollPosition.Y;
                        Check(afterScrollY == beforeScrollY, "periodic ApplyState tick #" + tick + " preserves exact scroll offset (" + afterScrollY + "==" + beforeScrollY + ")");
                    }

                    int collapsedHeight = view.Canvas.DesiredHeight;
                    view.Canvas.ShowAllEvents = true;
                    Application.DoEvents();
                    Check(view.Canvas.DesiredHeight > collapsedHeight && view.ScrollContainer.AutoScrollMinSize.Height == view.Canvas.DesiredHeight,
                        "expanding event timeline grows canvas and AutoScrollMinSize");
                    Check(-view.ScrollContainer.AutoScrollPosition.Y == beforeScrollY, "expanding timeline retains scroll position");

                    Check(view.IsStandaloneTimerRunning, "visible standalone NetworkGuardView runs animation timer");
                    hostForm.Hide();
                    Application.DoEvents();
                    Check(!view.IsStandaloneTimerRunning, "hidden NetworkGuardView automatically stops animation timer");
                    int framesBefore = view.Animator.FrameCount;
                    view.AdvanceHostFrame();
                    Check(view.Animator.FrameCount == framesBefore, "hidden view skips animation stepping to save CPU");
                    view.SetHostDriven(true);
                    hostForm.Show();
                    Application.DoEvents();
                    Check(!view.IsStandaloneTimerRunning, "host-driven view keeps standalone timer stopped even when visible");
                    int hostBefore = view.Animator.FrameCount;
                    view.AdvanceHostFrame();
                    Check(view.Animator.FrameCount == hostBefore + 1, "host-driven visible view advances animation frame on demand");
                    hostForm.Hide();

                    // Button visibility states: configured healthy vs unconfigured setup banner vs locked drift
                    var hiddenNormal = view.Canvas.HiddenChildren();
                    Check(!hiddenNormal.Contains(view.Canvas.ManualLockBtn) &&
                        !hiddenNormal.Contains(view.Canvas.ConfigureBtn) &&
                        hiddenNormal.Contains(view.Canvas.UnlockBtn) &&
                        hiddenNormal.Contains(view.Canvas.SetupBtn),
                        "configured healthy guard view shows manual lock and hides setup banner");

                    view.ApplyState(new NetworkGuardConfig(), SampleGuardState(false, false, false, 4), false);
                    var hiddenFresh = view.Canvas.HiddenChildren();
                    Check(!hiddenFresh.Contains(view.Canvas.SetupBtn) && hiddenFresh.Contains(view.Canvas.ManualLockBtn),
                        "unconfigured guard view shows first-run setup banner");

                    view.ApplyState(cfg, SampleGuardState(true, false, true, 6), false);
                    var hiddenLockedDrift = view.Canvas.HiddenChildren();
                    Check(!hiddenLockedDrift.Contains(view.Canvas.UnlockBtn) &&
                        !hiddenLockedDrift.Contains(view.Canvas.RestoreUnlockBtn) &&
                        hiddenLockedDrift.Contains(view.Canvas.ManualLockBtn),
                        "locked drift state shows both unlock and restore-node-and-unlock buttons");

                    var autoToggleEvents = new List<bool>();
                    view.AutoUnlockToggled += on => autoToggleEvents.Add(on);
                    cfg.AutoUnlockEnabled = false;
                    view.ApplyState(cfg, SampleGuardState(false, false, false, 4), false);
                    Check(!view.Canvas.AutoUnlockToggle.Checked && autoToggleEvents.Count == 0,
                        "ApplyState syncs AutoUnlockToggle without spuriously firing AutoUnlockToggled");
                    view.Canvas.AutoUnlockToggle.Checked = true;
                    Check(autoToggleEvents.Count == 1 && autoToggleEvents[0] == true,
                        "toggling AutoUnlockToggle fires AutoUnlockToggled event");
                    cfg.AutoUnlockEnabled = true;

                    NetworkGuardState stRisk = SampleGuardState(false, false, false, 6);
                    stRisk.StartupGuardRisk = true;
                    stRisk.StartupGuardNeedsElevation = true;
                    stRisk.StartupGuardSummary = "检测到自启风险：CoworkVMService=AUTO_START(2)";
                    view.ApplyState(cfg, stRisk, false);
                    var hiddenStartupRisk = view.Canvas.HiddenChildren();
                    Check(!hiddenStartupRisk.Contains(view.Canvas.FixStartupBtn), "startup-risk state shows fix-startup button");

                    view.Canvas.ShowAllEvents = false;
                    view.ApplyState(cfg, SampleGuardState(false, false, false, 80), false);
                    Check(view.Canvas.VisibleTimelineCount == NetworkGuardCanvas.CollapsedVisibleEvents &&
                        view.Canvas.VisibleTimelineCount == 3 &&
                        !view.Canvas.HiddenChildren().Contains(view.Canvas.ToggleEventsBtn),
                        "timeline defaults to 3 collapsed rows and shows toggle button for 80 events");
                    view.Canvas.ShowAllEvents = true;
                    Check(view.Canvas.VisibleTimelineCount == NetworkGuardCanvas.DefaultVisibleEvents &&
                        view.Canvas.VisibleTimelineCount == 12,
                        "expanding timeline caps visible rows at 12 even with 80 events");
                }

                // C. Multi-theme & Multi-DPI (96 & 144 DPI) layout & paint checks for View, AlertDialog and SettingsDialog
                foreach (string theme in new[] { "light", "dark" })
                {
                    foreach (int dpi in new[] { 96, 144 })
                    {
                        Theme.Init(theme);
                        Theme.Dpi = dpi;
                        using (var view = new NetworkGuardView { Size = new Size(Theme.S(760), Theme.S(460)) })
                        {
                            view.CreateControl();
                            NetworkGuardState fullAlertState = SampleGuardState(true, true, true, 14);
                            fullAlertState.StartupGuardRisk = true;
                            fullAlertState.StartupGuardSummary = "检测到自启风险：CoworkVMService=AUTO_START(2)";
                            fullAlertState.ConsecutiveRecoverySuccesses = 2;
                            fullAlertState.AutoUnlockStatus = "自动解锁核验中：固定节点已就位，网络稳定确认 2/3（出口 " + FixtureExitIp + " · 42 ms），达标后自动放行。";
                            view.ApplyState(cfg, fullAlertState, false);
                            var hidden = view.Canvas.HiddenChildren();
                            var visibleBtns = view.Canvas.Controls.Cast<Control>().Where(c => !hidden.Contains(c)).ToList();
                            bool allInside = visibleBtns.All(b => view.Canvas.ClientRectangle.Contains(b.Bounds));
                            bool noneOverlap = true;
                            for (int i = 0; i < visibleBtns.Count; i++)
                                for (int j = i + 1; j < visibleBtns.Count; j++)
                                    if (visibleBtns[i].Bounds.IntersectsWith(visibleBtns[j].Bounds)) noneOverlap = false;
                            Check(allInside && noneOverlap && visibleBtns.Contains(view.Canvas.AutoUnlockToggle),
                                "NetworkGuardCanvas buttons and AutoUnlockToggle fit without overlap (" + theme + " " + dpi + "dpi)");

                            Rectangle lane = view.Canvas.CheckpointLaneRect;
                            bool laneInHero = view.Canvas.HeroCardRect.Contains(lane);
                            Control[] heroBtns = { view.Canvas.UnlockBtn, view.Canvas.RestoreUnlockBtn, view.Canvas.ManualLockBtn, view.Canvas.CheckNowBtn, view.Canvas.ConfigureBtn, view.Canvas.CalibrateBtn, view.Canvas.AutoGuardToggle, view.Canvas.AutoUnlockToggle };
                            bool laneBelowBtns = heroBtns.Where(b => !hidden.Contains(b)).All(b => lane.Top >= b.Bottom);
                            Check(laneInHero && laneBelowBtns, "checkpoint patrol lane fits inside hero card below action buttons (" + theme + " " + dpi + "dpi)");

                            using (var bmp = new Bitmap(Math.Max(1, view.Canvas.Width), Math.Min(Theme.S(800), Math.Max(1, view.Canvas.Height))))
                                view.Canvas.DrawToBitmap(bmp, new Rectangle(Point.Empty, bmp.Size));
                            Check(true, "NetworkGuardCanvas paints cleanly (" + theme + " " + dpi + "dpi)");
                        }

                        foreach (int narrowDp in new[] { 360, 540 })
                        {
                            using (var narrowView = new NetworkGuardView { Size = new Size(Theme.S(narrowDp), Theme.S(460)) })
                            {
                                narrowView.CreateControl();
                                NetworkGuardState narrowState = SampleGuardState(true, false, true, 4);
                                narrowState.ConsecutiveRecoverySuccesses = 2;
                                narrowState.AutoUnlockStatus = "自动解锁核验中：固定节点已就位，网络稳定确认 2/3（出口 " + FixtureExitIp + " · 42 ms），达标后自动放行。";
                                narrowView.ApplyState(cfg, narrowState, false);
                                var nhidden = narrowView.Canvas.HiddenChildren();
                                var nvisible = narrowView.Canvas.Controls.Cast<Control>().Where(c => !nhidden.Contains(c)).ToList();
                                bool nInside = nvisible.All(b => narrowView.Canvas.ClientRectangle.Contains(b.Bounds));
                                bool nNoOverlap = true;
                                for (int i = 0; i < nvisible.Count; i++)
                                    for (int j = i + 1; j < nvisible.Count; j++)
                                        if (nvisible[i].Bounds.IntersectsWith(nvisible[j].Bounds)) nNoOverlap = false;
                                Check(nInside && nNoOverlap,
                                    "NetworkGuardCanvas narrow width " + narrowDp + "dp fits toggles and buttons without overlap (" + theme + " " + dpi + "dpi)");
                            }
                        }

                        using (var settingsDlg = new NetworkGuardSettingsDialog(null, cfg))
                        {
                            settingsDlg.CreateControl();
                            var allChildren = settingsDlg.Controls.Cast<Control>().ToList();
                            bool inside = allChildren.All(c => settingsDlg.ClientRectangle.Contains(c.Bounds));
                            Check(inside, "NetworkGuardSettingsDialog controls fit cleanly inside bounds (" + theme + " " + dpi + "dpi)");
                        }

                        using (var dlg = new NetworkGuardAlertDialog())
                        {
                            dlg.FormBorderStyle = FormBorderStyle.None;
                            NetworkGuardState alertState = SampleGuardState(true, false, false, 3);
                            alertState.LockReason = "检测到出口 IP 漂移（实测 " + DriftExitIp + "，锁定基准 " + FixtureExitIp + "），已强切门控 REJECT 并切断连接。";
                            alertState.AutoUnlockStatus = "自动解锁核验中：固定节点已就位，网络稳定确认 1/3（出口 " + FixtureExitIp + " · 42 ms），达标后自动放行。";
                            dlg.UpdateAlert(alertState, cfg);
                            Check(!dlg.IsAnimationRunning, "hidden alert dialog does not start animation timer (" + theme + " " + dpi + "dpi)");
                            Check(dlg.Animator.LockProgress < 1f && dlg.Animator.ImpactRipple > 0f, "alert dialog arms lock-closing entrance animation (" + theme + " " + dpi + "dpi)");
                            Check(dlg.RecoveryActionText.IndexOf("1/3", StringComparison.Ordinal) >= 0,
                                "alert dialog reflects live auto-unlock status (" + theme + " " + dpi + "dpi)");
                            int layoutPasses = dlg.LayoutPassCount;
                            int stableHeight = dlg.ClientSize.Height;
                            dlg.UpdateAlert(alertState, cfg);
                            Check(dlg.LayoutPassCount == layoutPasses,
                                "identical UpdateAlert skips redundant relayout (" + theme + " " + dpi + "dpi)");
                            for (int step = 0; step < 30; step++) dlg.Animator.Step(0.04f);
                            float settledProgress = dlg.Animator.LockProgress;
                            alertState.AutoUnlockStatus = "自动解锁已关闭";
                            dlg.UpdateAlert(alertState, cfg);
                            Check(dlg.Animator.LockProgress == settledProgress && dlg.ClientSize.Height == stableHeight,
                                "1-line/2-line recovery status switch keeps alert height stable without restarting entrance animation (" + theme + " " + dpi + "dpi)");
                            Check(dlg.ReasonCardBounds.Bottom < dlg.ActionsCardBounds.Top, "alert dialog stacks reason card above actions card (" + theme + " " + dpi + "dpi)");
                            var dlgBtns = dlg.Controls.Cast<Control>().ToList();
                            bool btnsInside = dlgBtns.All(b => dlg.ClientRectangle.Contains(b.Bounds));
                            bool btnsSeparate = !dlgBtns[0].Bounds.IntersectsWith(dlgBtns[1].Bounds) &&
                                                !dlgBtns[1].Bounds.IntersectsWith(dlgBtns[2].Bounds) &&
                                                !dlgBtns[0].Bounds.IntersectsWith(dlgBtns[2].Bounds);
                            Check(btnsInside && btnsSeparate, "alert dialog action pills inside client and separate (" + theme + " " + dpi + "dpi)");
                            using (var bmp = new Bitmap(Math.Max(1, dlg.ClientSize.Width), Math.Max(1, dlg.ClientSize.Height)))
                                dlg.DrawToBitmap(bmp, new Rectangle(Point.Empty, bmp.Size));
                            Check(true, "NetworkGuardAlertDialog paints cleanly (" + theme + " " + dpi + "dpi)");
                        }

                        using (var journey = new CompactJourney { Width = Theme.S(760) })
                        {
                            journey.Update("小克被警报红灯吓到啦 · 网络已锁死", "已触发应急熔断，请核验恢复后解锁。", PetState.Alarm);
                            journey.AdvanceFrame(24);
                            using (var jBmp = new Bitmap(Math.Max(1, journey.Width), Math.Max(1, journey.Height)))
                                journey.DrawToBitmap(jBmp, new Rectangle(Point.Empty, jBmp.Size));
                            Check(true, "CompactJourney renders alarm banner (" + theme + " " + dpi + "dpi)");
                        }

                        var alarmRow = new Row
                        {
                            Profile = new Profile { Id = "p-alarm", Name = "账号 A", Dir = "C:\\fake\\alarm" },
                            Name = "账号 A",
                            Sub = "user@example.test · 8 个会话",
                            Badge = "运行中",
                            Primary = "使用中",
                            PrimaryEnabled = false,
                            Running = true
                        };
                        using (var alarmCard = new Card(alarmRow) { Width = Theme.S(760), Resident = true, Alarm = true, AnimationFrame = 18 })
                        {
                            alarmCard.CreateControl();
                            alarmCard.PerformLayout();
                            using (var cBmp = new Bitmap(Math.Max(1, alarmCard.Width), Math.Max(1, alarmCard.Height)))
                                alarmCard.DrawToBitmap(cBmp, new Rectangle(Point.Empty, cBmp.Size));
                            Check(alarmCard.ClientRectangle.Contains(alarmCard.Go.Bounds) && alarmCard.ClientRectangle.Contains(alarmCard.More.Bounds),
                                "alarm Card actions stay inside bounds (" + theme + " " + dpi + "dpi)");
                        }
                    }
                }

                // D. Police & Soldier outfit + armed sentry & lever-pull rendering checks
                float outfitSavedDpi = Theme.Dpi;
                try
                {
                    Theme.Dpi = 96f;
                    using (var bmp = new Bitmap(60, 40))
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.Clear(Color.White);
                        PetScene.Sprite(g, 0, 0, PetState.Walking, 0, false, null, PetOutfit.Police);
                        Color cap = bmp.GetPixel(10, 5);
                        Color bagSpot = bmp.GetPixel(44, 28);
                        Color policeRifleSpot = bmp.GetPixel(31, 8);
                        Check(cap.R == 40 && cap.G == 62 && cap.B == 110, "police outfit draws navy cap pixels at (10,5)");
                        Check(bagSpot.R == 255 && bagSpot.G == 255 && bagSpot.B == 255, "police walking patrol omits suitcase at (44,28)");
                        Check(!(policeRifleSpot.R == 58 && policeRifleSpot.G == 62 && policeRifleSpot.B == 68), "police walking does not hold sentry rifle");

                        g.Clear(Color.White);
                        PetScene.Sprite(g, 0, 0, PetState.Waiting, 0, false, null, PetOutfit.Soldier);
                        Color helmet = bmp.GetPixel(10, 5);
                        Color rifleBarrel = bmp.GetPixel(31, 8);
                        Check(helmet.R == 108 && helmet.G == 124 && helmet.B == 72, "soldier outfit draws olive helmet pixels at (10,5)");
                        Check(rifleBarrel.R == 58 && rifleBarrel.G == 62 && rifleBarrel.B == 68, "soldier sentry in Waiting holds rifle barrel at (31,8)");

                        g.Clear(Color.White);
                        PetScene.Sprite(g, 0, 0, PetState.Alarm, 0, false, null, PetOutfit.Soldier);
                        Color alarmFront = bmp.GetPixel(31, 8);
                        Color slungBarrel = bmp.GetPixel(5, 4);
                        Check(!(alarmFront.R == 58 && alarmFront.G == 62 && alarmFront.B == 68), "soldier in Alarm releases front rifle to pull lever");
                        Check(slungBarrel.R == 58 && slungBarrel.G == 62 && slungBarrel.B == 68, "soldier in Alarm slings rifle behind back at (5,4)");

                        g.Clear(Color.White);
                        PetScene.Sprite(g, 0, 0, PetState.Alarm, 18, false, null, PetOutfit.Police);
                        PetScene.Sprite(g, 0, 0, PetState.Resting, 24, true, null, PetOutfit.Soldier);
                        Check(true, "outfits render cleanly in Alarm and Resting states");
                    }
                }
                finally
                {
                    Theme.Dpi = outfitSavedDpi;
                }
            }
            finally
            {
                Theme.Init(savedDark ? "dark" : "light");
                Theme.Dpi = savedDpi;
            }
        }
    }
}
