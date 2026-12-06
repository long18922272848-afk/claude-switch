using System;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace ClaudeAccountSync
{
    static class UsageMonitorTests
    {
        public static int Run(string temporaryRoot)
        {
            int passed = 0;
            Action<bool, string> check = (ok, name) => { if (!ok) throw new Exception("Usage monitor: " + name); passed++; };
            var time = DateTimeOffset.UtcNow.AddMinutes(-10);
            var old = UsageParser.Parse("{\"five_hour\":{\"utilization\":80},\"seven_day\":{\"utilization\":22}}", "p", "account-a", UsageSource.DesktopUi, time);
            var same = UsageParser.Parse("{\"five_hour\":{\"utilization\":80}}", "p", "account-a", UsageSource.DesktopUi, time.AddMinutes(10));
            var merged = UsageMonitor.Merge(old, same);
            check(merged.Weekly.UsedPercent == 22 && UsageDisplay.WindowObservedAt(merged, merged.Weekly) == time, "partial footer preserves weekly observation date");
            check(UsageDisplay.WindowObservedAt(merged, merged.FiveHour) == same.ObservedAt, "actual visible footer observation gets its own capture time");
            check(!UsageDisplay.IsCurrent(merged, merged.Weekly, time.AddMinutes(10)), "uncaptured weekly value stays stale");
            same.FiveHour.UsedPercent = 100;
            merged = UsageMonitor.Merge(old, same);
            check(UsageDisplay.WindowObservedAt(merged, merged.FiveHour) == same.ObservedAt && UsageDisplay.WindowObservedAt(merged, merged.Weekly) == time, "new five-hour value does not rejuvenate old weekly value");
            check(old.FiveHour.UsedPercent == 80 && old.Windows.All(w => !w.ObservedAt.HasValue), "merging never mutates previous shared snapshot");
            same.AccountId = "account-b";
            check(UsageMonitor.Merge(old, same).Weekly == null, "another account cannot inherit weekly usage");
            same.AccountId = "account-a"; same.ProfileId = "other-profile";
            check(UsageMonitor.Merge(old, same).Weekly == null, "another profile cannot inherit weekly usage");
            var newerHistory = UsageParser.Parse("{\"five_hour\":{\"utilization\":40}}", "p", "account-a", UsageSource.DesktopHistory, time.AddMinutes(5));
            var preferred = UsageMonitor.PreferNewest(old, newerHistory);
            check(preferred.FiveHour.UsedPercent == 40 && preferred.Weekly.UsedPercent == 22, "newer native history does not get hidden by old page cache");
            check(preferred.FiveHour.Source == UsageSource.DesktopHistory && preferred.Weekly.Source == UsageSource.DesktopUi && preferred.FiveHour.ResetText == null, "mixed observations keep individual source and never borrow a reset");
            check(UsageDisplay.RemainingPercent(preferred, preferred.FiveHour, time.AddMinutes(5)) == null, "native history is never promoted to current remaining quota");
            newerHistory.AccountId = "different";
            check(UsageMonitor.PreferNewest(old, newerHistory) == old, "newer record for another identity is not merged");
            var gathered = UsageParser.Parse("{\"five_hour\":{\"utilization\":71},\"seven_day\":{\"utilization\":82}}", "p", "account-a", UsageSource.DesktopUi, time);
            var published = UsageParser.Parse("{\"five_hour\":{\"utilization\":87},\"seven_day\":{\"utilization\":84}}", "p", "account-a", UsageSource.DesktopUi, time.AddMinutes(10));
            var latest = UsageMonitor.PreferNewest(gathered, published);
            check(latest.FiveHour.UsedPercent == 87 && latest.Weekly.UsedPercent == 84 && latest.ObservedAt == published.ObservedAt,
                "late old Gather cannot overwrite newer same-account published percentages");
            var official = UsageParser.Parse("{\"five_hour\":{\"utilization\":31},\"seven_day\":{\"utilization\":5,\"resets_at\":\"2026-11-28T04:59:59Z\"}}",
                "p", "account-a", UsageSource.DesktopCachedApi, time);
            var footer = UsageParser.Parse("{\"five_hour\":{\"utilization\":32,\"reset_text\":\"於 下午8:30 重設\"}}",
                "p", "account-a", UsageSource.DesktopUi, time.AddMinutes(3));
            var card = UsageMonitor.PreferNewest(footer, UsageMonitor.PreferNewest(official, null));
            check(card.FiveHour.UsedPercent == 32 && card.FiveHour.ResetText == "於 下午8:30 重設" && card.Weekly.UsedPercent == 5 &&
                card.Weekly.ResetsAt.HasValue && card.Weekly.Source == UsageSource.DesktopCachedApi && card.Weekly.ObservedAt == time,
                "traditional live footer and account-bound cached weekly response combine without retiming the week");
            check(UsageMonitor.PreferNewest(null, official) == official, "cached limits alone remain available with the window closed");
            gathered.Source = UsageSource.DesktopHistory;
            latest = UsageMonitor.PreferNewest(gathered, published);
            check(latest.Source == UsageSource.DesktopUi && latest.Windows.All(w => w.Source == UsageSource.DesktopUi),
                "all newer UI windows restore snapshot and per-window UI provenance");
            CheckResetMerging(check);
            CheckRefresh(temporaryRoot, check);
            return passed;
        }

        static UsageSnapshot Percentage(string key, double percent, UsageSource source, DateTimeOffset at)
        {
            return new UsageSnapshot { ProfileId = "fixture", AccountId = "fixture-account", Source = source, ObservedAt = at,
                Windows = { new UsageWindow { Key = key, Label = UsageParser.Label(key), UsedPercent = percent } } };
        }

        static void CheckResetMerging(Action<bool, string> check)
        {
            var t = new DateTimeOffset(2026, 11, 19, 13, 0, 0, TimeSpan.Zero);
            var page = Percentage("five_hour", 20, UsageSource.DesktopUi, t);
            page.FiveHour.ResetsAt = t.AddHours(2);
            var later = Percentage("five_hour", 26, UsageSource.DesktopHistory, t.AddMinutes(6));
            var combined = UsageMonitor.PreferNewest(page, later);
            check(combined.FiveHour.ResetsAt == t.AddHours(2) && combined.FiveHour.ResetObservedAt == t &&
                combined.FiveHour.ObservedAt == later.ObservedAt && combined.FiveHour.Source == UsageSource.DesktopHistory &&
                combined.FiveHour.UsedPercent == 26, "new percentage preserves an unexpired page deadline and both origins");
            check(!UsageDisplay.CurrentUsedPercent(combined, combined.FiveHour, later.ObservedAt).HasValue,
                "carrying a deadline never turns historical utilization live");
            var delayed = Percentage("five_hour", 88, UsageSource.DesktopUi, t.AddMinutes(4));
            check(!UsageMonitor.PreferNewest(combined, delayed).FiveHour.ResetsAt.HasValue,
                "a delayed higher intermediate reading invalidates an already-carried reset after a rollover");
            later.ObservedAt = t.AddHours(2);
            check(!UsageMonitor.PreferNewest(page, later).FiveHour.ResetsAt.HasValue, "new cycle at the old deadline does not inherit it");
            later.ObservedAt = t.AddMinutes(2);
            later.FiveHour.UsedPercent = 2;
            check(!UsageMonitor.PreferNewest(page, later).FiveHour.ResetsAt.HasValue, "a falling percentage invalidates the earlier cycle's deadline");
            later.FiveHour.UsedPercent = 40;
            later.AccountId = "another-account";
            check(!UsageMonitor.PreferNewest(later, page).FiveHour.ResetsAt.HasValue, "different signed-in account cannot inherit a reset");
            later.AccountId = page.AccountId;
            later.ProfileId = "another-profile";
            check(!UsageMonitor.PreferNewest(later, page).FiveHour.ResetsAt.HasValue, "different profile cannot inherit a reset");

            page.FiveHour.ResetsAt = null; page.FiveHour.ResetText = "周五 22:00 重置";
            var compact = Percentage("five_hour", 20, UsageSource.DesktopUi, t);
            combined = UsageMonitor.PreferNewest(compact, page);
            check(combined.FiveHour.ResetText == page.FiveHour.ResetText && combined.FiveHour.ResetObservedAt == t,
                "equally timed percentage-only draw cannot erase the verified reset");
            var recentHistory = Percentage("five_hour", 21, UsageSource.DesktopHistory, t.AddMinutes(1));
            combined = UsageMonitor.PreferNewest(page, recentHistory);
            check(combined.FiveHour.ResetText == page.FiveHour.ResetText && combined.FiveHour.ResetObservedAt == t,
                "newer native record keeps time text as a dated prior observation");
            compact.ObservedAt = t.AddHours(4);
            compact.FiveHour.UsedPercent = 30;
            combined = UsageMonitor.PreferNewest(compact, combined);
            check(combined.FiveHour.ResetObservedAt == t, "repeated merges do not refresh an old reset hint");
            compact.ObservedAt = t.AddHours(5);
            check(UsageMonitor.PreferNewest(compact, combined).FiveHour.ResetText == null,
                "five-hour reset hint expires from its original timestamp");
            var earlyWeek = Percentage("seven_day", 4, UsageSource.DesktopUi, t);
            earlyWeek.Weekly.ResetText = "星期日 22:00 重置";
            var lateWeek = Percentage("seven_day", 8, UsageSource.DesktopHistory, t.AddDays(5));
            check(UsageMonitor.PreferNewest(earlyWeek, lateWeek).Weekly.ResetObservedAt == t, "weekly hint has its own longer span");
            lateWeek.ObservedAt = t.AddDays(7);
            check(UsageMonitor.PreferNewest(earlyWeek, lateWeek).Weekly.ResetText == null, "weekly hint expires at one week");

            var unused = Percentage("five_hour", 0, UsageSource.DesktopUi, t);
            unused.FiveHour.ResetText = "从您发送第一条消息时开始计算";
            check(UsageMonitor.Merge(unused, Percentage("five_hour", 1, UsageSource.DesktopUi, t.AddMinutes(1))).FiveHour.ResetText == null,
                "the first-message hint never follows the first nonzero usage");
            var zeroHistory = Percentage("five_hour", 0, UsageSource.DesktopHistory, t.AddMinutes(1));
            var idle = UsageMonitor.PreferNewest(unused, zeroHistory);
            check(idle.FiveHour.ResetText == unused.FiveHour.ResetText && idle.FiveHour.ResetObservedAt == t &&
                UsageDisplay.ResetDescription(idle.FiveHour, zeroHistory.ObservedAt, idle).StartsWith("上次显示"),
                "a later zero keeps the page's dated first-message explanation");
            var compactZero = Percentage("five_hour", 0, UsageSource.DesktopUi, t.AddHours(4));
            idle = UsageMonitor.PreferNewest(compactZero, idle);
            check(idle.FiveHour.ResetObservedAt == t && idle.FiveHour.ResetText == unused.FiveHour.ResetText,
                "multiple zero-percent samples do not renew the first-message explanation");
            check(UsageMonitor.PreferNewest(zeroHistory, compactZero).FiveHour.ResetText == null,
                "zero-percent observations alone do not invent first-message state");
            compactZero.ObservedAt = t.AddHours(5);
            check(UsageMonitor.PreferNewest(compactZero, idle).FiveHour.ResetText == null,
                "five-hour first-message explanation expires from the original page read");
            zeroHistory.AccountId = "different";
            check(UsageMonitor.PreferNewest(zeroHistory, unused).FiveHour.ResetText == null,
                "zero-percent history for another account cannot inherit first-message text");
            var unusedWeek = Percentage("seven_day", 0, UsageSource.DesktopUi, t);
            unusedWeek.Weekly.ResetText = "Starts with your first message";
            var weeklyZero = Percentage("seven_day", 0, UsageSource.DesktopHistory, t.AddDays(6));
            check(UsageMonitor.PreferNewest(unusedWeek, weeklyZero).Weekly.ResetObservedAt == t,
                "an unused weekly limit retains the original page wording through day six");
            weeklyZero.ObservedAt = t.AddDays(7);
            check(UsageMonitor.PreferNewest(unusedWeek, weeklyZero).Weekly.ResetText == null,
                "weekly first-message wording expires at the original seven-day horizon");
        }

        static void CheckRefresh(string root, Action<bool, string> check)
        {
            const string account = "11111111-1111-4111-8111-111111111111";
            var engine = new Engine(Path.Combine(root, "profile"), false, Path.Combine(root, "claude"), Path.Combine(root, "state"));
            Profile profile = engine.Profiles[0];
            Directory.CreateDirectory(profile.Dir);
            File.WriteAllText(Path.Combine(profile.Dir, "config.json"), "{\"windowSizeWasSignedIn\":true,\"lastKnownAccountUuid\":\"" + account + "\"}");
            var old = UsageParser.Parse("{\"five_hour\":{\"utilization\":71},\"seven_day\":{\"utilization\":82}}", profile.Id, account, UsageSource.DesktopUi, DateTimeOffset.UtcNow.AddMinutes(-10));
            old.Weekly.ResetText = "星期日 22:00 重置";
            UsageStore.Save(engine, profile, old);
            using (var entered = new ManualResetEvent(false))
            using (var release = new ManualResetEvent(false))
            {
                int calls = 0, notifications = 0;
                UsageHistoryResult published = null;
                var monitor = new UsageMonitor(engine, p =>
                {
                    Interlocked.Increment(ref calls);
                    entered.Set();
                    if (!release.WaitOne(5000)) throw new TimeoutException("Fixture sampler was not released");
                    return new UsageHistoryResult { Snapshot = UsageParser.Parse("{\"five_hour\":{\"utilization\":87},\"seven_day\":{\"utilization\":84}}", p.Id, account, UsageSource.DesktopUi, DateTimeOffset.UtcNow), Message = "fixture observation" };
                });
                // A failed display subscriber must not suppress later subscribers or leave sampling busy.
                monitor.Updated += (p, value) => { throw new InvalidOperationException("fixture display failure"); };
                monitor.Updated += (p, value) => { published = value; Interlocked.Increment(ref notifications); };
                Task first = monitor.RefreshAsync();
                try
                {
                    check(entered.WaitOne(3000), "refresh starts injected sampler off caller thread");
                    Task second = monitor.RefreshAsync();
                    monitor.RequestRefresh();
                    check(object.ReferenceEquals(first, second) && calls == 1, "concurrent timer and manual refresh share one sample");
                    check(!first.IsCompleted && monitor.Read(profile).Snapshot.FiveHour.UsedPercent == 71 && notifications == 0,
                        "refresh task remains pending while only the old value is available");
                }
                finally { release.Set(); }
                check(first.Wait(3000), "refresh task completes after sampler publication");
                var latest = monitor.Read(profile).Snapshot;
                check(latest.FiveHour.UsedPercent == 87 && latest.Weekly.UsedPercent == 84,
                    "awaited refresh returns current percentages instead of the old cache");
                check(notifications == 1 && published.Snapshot.FiveHour.UsedPercent == 87 && published.Snapshot.Weekly.UsedPercent == 84,
                    "update event publishes the merged current reading despite another subscriber failure");
                check(UsageStore.Read(engine, profile).FiveHour.UsedPercent == 87, "refresh completes only after updated observation is saved");
                var saved = UsageStore.Read(engine, profile);
                check(saved.Weekly.ResetText == old.Weekly.ResetText && saved.Weekly.ResetObservedAt == old.ObservedAt,
                    "fresh percentage-only observation preserves original reset evidence across cache reload");
                Task next = monitor.RefreshAsync();
                check(!object.ReferenceEquals(first, next) && next.Wait(3000) && calls == 2 && notifications == 2,
                    "subscriber failures do not leave future refreshes blocked");
            }
        }
    }
}
