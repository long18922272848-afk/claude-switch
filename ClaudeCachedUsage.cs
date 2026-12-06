using System;
using System.Collections.Generic;
using System.IO;
using System.Security;

namespace ClaudeAccountSync
{
    static class ClaudeCachedUsage
    {
        internal static UsageSnapshot Read(Engine engine, Profile profile)
        {
            if (profile == null) return null;
            string account = engine.ActiveAccount(profile);
            Guid parsed;
            if (!Guid.TryParseExact(account, "D", out parsed)) return null;
            try
            {
                string org = UsageHistoryReader.UniqueOrganization(profile.Dir, account);
                if (org == null) return null;
                var response = ClaudeHttpCache.ReadJson(profile.Dir, "/api/organizations/" + org + "/usage", DateTimeOffset.UtcNow);
                if (response == null) return null;
                var snapshot = FromResponse(response, profile.Id, account);
                if (!string.Equals(account, engine.ActiveAccount(profile), StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(org, UsageHistoryReader.UniqueOrganization(profile.Dir, account), StringComparison.OrdinalIgnoreCase)) return null;
                return snapshot;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (SecurityException) { return null; }
        }

        internal static UsageSnapshot FromResponse(ClaudeHttpCache.Response response, string profileId, string account)
        {
            var result = new UsageSnapshot { ProfileId = profileId, AccountId = account, Source = UsageSource.DesktopCachedApi, ObservedAt = response.ObservedAt };
            foreach (string key in new[] { "five_hour", "seven_day", "seven_day_opus", "seven_day_sonnet" })
            {
                var row = UsageParser.Get(response.Json, key) as Dictionary<string, object>;
                double? percent = UsageParser.Percent(UsageParser.Get(row, "utilization"));
                if (!percent.HasValue) continue;
                var reset = UsageParser.Timestamp(UsageParser.Get(row, "resets_at"));
                result.Windows.Add(new UsageWindow { Key = key, Label = UsageParser.Label(key), UsedPercent = percent, ResetsAt = reset });
            }
            return result.Windows.Count == 0 ? null : result;
        }
    }
}
