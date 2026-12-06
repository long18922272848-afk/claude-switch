using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ClaudeAccountSync
{
    // UIA stays off the form thread and the task/sync work semaphore. A slow provider can
    // occupy at most this single background sampler; repeated timer ticks never queue more.
    sealed class UsageMonitor
    {
        readonly Engine engine;
        readonly Func<Profile, UsageHistoryResult> observe;
        readonly object gate = new object();
        readonly Dictionary<string, UsageHistoryResult> readings = new Dictionary<string, UsageHistoryResult>();
        Task activeRefresh = Task.FromResult(true);
        public event Action<Profile, UsageHistoryResult> Updated;

        public UsageMonitor(Engine engine) : this(engine, p => UsageDesktopReader.Read(engine, p)) { }
        internal UsageMonitor(Engine engine, Func<Profile, UsageHistoryResult> observe)
        { this.engine = engine; this.observe = observe; }

        public void RequestRefresh() { RefreshAsync(); }

        // All callers share the same in-flight read. A manual refresh can await this task
        // instead of displaying the cached value while accessibility sampling is unfinished.
        public Task RefreshAsync()
        {
            TaskCompletionSource<bool> completion;
            List<Profile> profiles;
            lock (gate)
            {
                if (!activeRefresh.IsCompleted) return activeRefresh;
                completion = new TaskCompletionSource<bool>();
                activeRefresh = completion.Task;
                try { profiles = engine.Profiles.ToList(); }
                catch { completion.SetResult(false); return activeRefresh; }
            }
            try
            {
                if (!ThreadPool.QueueUserWorkItem(_ => Sample(profiles, completion))) completion.TrySetResult(false);
            }
            catch { completion.TrySetResult(false); }
            return completion.Task;
        }

        void Sample(List<Profile> profiles, TaskCompletionSource<bool> completion)
        {
            try
            {
                foreach (var profile in profiles)
                {
                    UsageHistoryResult result;
                    try { result = observe(profile); }
                    catch { result = new UsageHistoryResult { Message = "当前用量页面暂时无法读取" }; }
                    if (result.Snapshot != null)
                    {
                        UsageSnapshot previous = UsageStore.Read(engine, profile);
                        UsageSnapshot merged = Merge(previous, result.Snapshot);
                        try { UsageStore.Save(engine, profile, merged); }
                        catch (IOException) { result = new UsageHistoryResult { Message = "用量采样未保存，等待重新核验账号" }; }
                        catch (UnauthorizedAccessException) { result = new UsageHistoryResult { Message = "用量采样未保存，无法写入缓存" }; }
                        if (result.Snapshot != null) result.Snapshot = merged;
                    }
                    lock (gate) readings[profile.Id] = result;
                    Publish(profile, Read(profile));
                }
            }
            catch { engine.Log("usage sampler failed; previous observations retained"); }
            finally { completion.TrySetResult(true); }
        }

        void Publish(Profile profile, UsageHistoryResult result)
        {
            var handlers = Updated;
            if (handlers == null) return;
            foreach (Action<Profile, UsageHistoryResult> handler in handlers.GetInvocationList())
                try { handler(profile, result); }
                catch { engine.Log("usage display update failed; observation retained"); }
        }

        public UsageHistoryResult Read(Profile profile)
        {
            string account = engine.ActiveAccount(profile);
            UsageHistoryResult last;
            lock (gate) readings.TryGetValue(profile.Id, out last);
            UsageSnapshot value = last == null ? null : last.Snapshot;
            if (value != null && !string.Equals(value.AccountId, account, StringComparison.OrdinalIgnoreCase)) value = null;
            if (value == null) value = UsageStore.Read(engine, profile);
            UsageHistoryResult history = UsageHistoryReader.Read(engine, profile);
            UsageSnapshot cached = account == null ? null : ClaudeCachedUsage.Read(engine, profile);
            UsageSnapshot combined = PreferNewest(cached, history.Snapshot);
            if (value != null && value.Source == UsageSource.DesktopUi) combined = PreferNewest(value, combined);
            if (combined != null && (!string.Equals(account, combined.AccountId, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(account, engine.ActiveAccount(profile), StringComparison.OrdinalIgnoreCase)))
                return new UsageHistoryResult { Message = "账号正在变更，等待重新读取额度" };
            string message = last == null ? "打开此账号的 Claude 用量详情可更新页面读数" : last.Message;
            if (cached != null) message += "。已核对该账号的 Claude 额度缓存，缓存读数保留原更新时间";
            else if (value == null && !string.IsNullOrEmpty(history.Message)) message += "。" + history.Message;
            return new UsageHistoryResult { Snapshot = combined, Message = message };
        }

        internal static UsageSnapshot PreferNewest(UsageSnapshot page, UsageSnapshot history)
        {
            if (page == null) return history;
            if (history == null || page.ProfileId != history.ProfileId || !string.Equals(page.AccountId, history.AccountId, StringComparison.OrdinalIgnoreCase)) return page;
            var result = new UsageSnapshot { ProfileId = page.ProfileId, AccountId = page.AccountId, Source = page.Source, ObservedAt = page.ObservedAt };
            foreach (var key in page.Windows.Select(w => w.Key).Union(history.Windows.Select(w => w.Key)))
            {
                var p = page.Find(key); var h = history.Find(key);
                DateTimeOffset pageAt = UsageDisplay.WindowObservedAt(page, p), historyAt = UsageDisplay.WindowObservedAt(history, h);
                bool useHistory = h != null && (p == null || historyAt > pageAt ||
                    (historyAt == pageAt && UsageDisplay.WindowSource(page, p) == UsageSource.DesktopHistory &&
                    UsageDisplay.WindowSource(history, h) != UsageSource.DesktopHistory));
                var source = useHistory ? history : page; var window = useHistory ? h : p;
                var other = useHistory ? p : h;
                result.Windows.Add(WithReset(window, source, other, useHistory ? page : history));
            }
            var sources = result.Windows.Select(w => w.Source.Value).Distinct().ToArray();
            if (sources.Length == 1) result.Source = sources[0];
            result.ObservedAt = result.Windows.Max(w => w.ObservedAt.Value);
            return result;
        }

        internal static UsageSnapshot Merge(UsageSnapshot previous, UsageSnapshot incoming)
        {
            if (incoming == null) return previous;
            return PreferNewest(incoming, previous != null && previous.Source == UsageSource.DesktopUi ? previous : null);
        }

        static UsageWindow WithReset(UsageWindow chosen, UsageSnapshot snapshot, UsageWindow other, UsageSnapshot otherSnapshot)
        {
            DateTimeOffset observed = UsageDisplay.WindowObservedAt(snapshot, chosen);
            var result = new UsageWindow { Key = chosen.Key, Label = chosen.Label, UsedPercent = chosen.UsedPercent,
                ResetsAt = chosen.ResetsAt, ResetText = chosen.ResetText, ResetObservedAt = chosen.ResetObservedAt,
                ObservedAt = observed, Source = UsageDisplay.WindowSource(snapshot, chosen) };
            if (other == null) return result;
            DateTimeOffset previousAt = UsageDisplay.WindowObservedAt(otherSnapshot, other);
            if (chosen.UsedPercent < other.UsedPercent && chosen.ResetObservedAt.HasValue &&
                chosen.ResetObservedAt.Value < previousAt && previousAt <= observed)
            {
                // A delayed middle sample can reveal a rollover after the carried reset was seen.
                result.ResetsAt = null; result.ResetText = null; result.ResetObservedAt = null;
            }
            if ((!other.ResetsAt.HasValue && string.IsNullOrEmpty(other.ResetText)) ||
                !chosen.UsedPercent.HasValue || !other.UsedPercent.HasValue || chosen.UsedPercent < other.UsedPercent) return result;
            if (UsageParser.FirstMessageReset(other.ResetText) && (chosen.UsedPercent != 0 || other.UsedPercent != 0)) return result;
            DateTimeOffset resetAtObservation = other.ResetObservedAt ?? previousAt;
            if ((chosen.ResetsAt.HasValue || !string.IsNullOrEmpty(chosen.ResetText)) &&
                (chosen.ResetObservedAt ?? observed) >= resetAtObservation) return result;
            // A percentage-only observation does not refresh the age of an earlier reset.
            // Raw text can only be a historical hint; its original capture time travels with it.
            if (previousAt > observed || resetAtObservation > observed ||
                (previousAt == observed && chosen.UsedPercent != other.UsedPercent)) return result;
            if (other.ResetsAt.HasValue)
            {
                if (other.ResetsAt.Value <= observed) return result;
            }
            else
            {
                TimeSpan period = chosen.Key == "five_hour" ? TimeSpan.FromHours(5) : TimeSpan.FromDays(7);
                if (observed - resetAtObservation >= period) return result;
            }
            result.ResetsAt = other.ResetsAt;
            result.ResetText = other.ResetText;
            result.ResetObservedAt = resetAtObservation;
            return result;
        }
    }
}
