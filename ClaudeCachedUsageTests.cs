using System;
using System.IO;
using System.Text;

namespace ClaudeAccountSync
{
    static class ClaudeCachedUsageTests
    {
        internal static int Run(string root)
        {
            int passed = 0;
            Action<bool> check = ok => { if (!ok) throw new Exception("Cached usage test failed at check " + (passed + 1)); passed++; };
            var engine = new Engine(Path.Combine(root, "profile"), false, Path.Combine(root, "code"), Path.Combine(root, "state"));
            var profile = engine.Profiles[0];
            string account = ClaudeHttpCacheTests.Account, org = ClaudeHttpCacheTests.Org;
            var member = Path.Combine(profile.Dir, @"local-agent-mode-sessions\skills-plugin", org, account);
            Directory.CreateDirectory(member);
            File.WriteAllText(Path.Combine(member, "manifest.json"), "{}");
            File.WriteAllText(Path.Combine(profile.Dir, "config.json"), "{\"windowSizeWasSignedIn\":true,\"lastKnownAccountUuid\":\"" + account + "\"}");
            const string json = "{\"five_hour\":{\"utilization\":32},\"seven_day\":{\"utilization\":5,\"resets_at\":\"2026-11-28T05:00:00Z\"}}";
            var now = DateTimeOffset.UtcNow;
            var at = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, TimeSpan.Zero).AddMinutes(-10);
            string key = "1/0/https://claude.ai/api/organizations/" + org + "/usage?via=plan";
            ClaudeHttpCacheTests.Fixture(profile.Dir, key, json, at);
            var record = ClaudeCachedUsage.Read(engine, profile);
            check(record != null && record.ObservedAt == at && record.AccountId == account && record.Source == UsageSource.DesktopCachedApi);
            check(record.FiveHour.UsedPercent == 32 && !record.FiveHour.ResetsAt.HasValue && record.Weekly.UsedPercent == 5 && record.Weekly.ResetsAt.Value.Hour == 5);
            check(!UsageDisplay.IsFresh(record, now));
            ClaudeHttpCacheTests.Fixture(profile.Dir, key, "{\"seven_day\":{\"utilization\":0},\"five_hour\":null}", at);
            record = ClaudeCachedUsage.Read(engine, profile);
            check(record != null && record.FiveHour == null && record.Weekly.UsedPercent == 0 && !record.Weekly.ResetsAt.HasValue);
            Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(member), "33333333-3333-4333-8333-333333333333"));
            check(ClaudeCachedUsage.Read(engine, profile) == null);
            check(ClaudeZstd.DecodeZstd(Encoding.ASCII.GetBytes("plain quota json"), 4096) == null);
            return passed;
        }
    }
}
