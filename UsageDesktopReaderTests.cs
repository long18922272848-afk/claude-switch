using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Automation;

namespace ClaudeAccountSync
{
    static class UsageDesktopReaderTests
    {
        static int passed;
        static readonly DateTimeOffset At = new DateTimeOffset(2026, 11, 8, 23, 57, 0, TimeSpan.FromHours(9));
        sealed class Fixture
        {
            public List<UsageDesktopReader.Node> Nodes = new List<UsageDesktopReader.Node>();
            public UsageDesktopReader.Node Doc, Main, Button, Section, Five, Week;
            public Fixture(bool settings)
            {
                Doc = Add(null, ControlType.Document, null);
                Doc.Url = "https://claude.ai/epitaxy?coldLaunch=1" + (settings ? "#settings/usage" : "");
                Main = Add(Doc, ControlType.Group, null); Main.Kind = "主要";
                Add(Main, ControlType.Edit, "提示词");
                Button = Add(Main, ControlType.Button, "用量：5 小时限额的 100%周一00:30 重置");
                Section = Add(Main, ControlType.Pane, settings ? "设置" : "用量");
                var heading = Add(Section, ControlType.Text, settings ? "您的用量" : "用量"); heading.Heading = true;
                if (!settings) Add(Section, ControlType.Hyperlink, "查看全部：设置中的用量").Url = "https://claude.ai/settings/usage";
                Add(Section, ControlType.Text, settings ? "当前会话" : "5 小时限额");
                Add(Section, ControlType.Text, "周一00:30 重置");
                Five = Add(Section, ControlType.ProgressBar, settings ? "当前会话" : "5 小时限额"); Five.Meter = true; Five.Percent = 100;
                Add(Section, ControlType.Text, "已使用100%");
                Add(Section, ControlType.Text, settings ? "本周" : "每周 · 所有模型");
                Add(Section, ControlType.Text, "星期日10:00 重置");
                Week = Add(Section, ControlType.ProgressBar, settings ? "本周" : "每周 · 所有模型"); Week.Meter = true; Week.Percent = 22;
                Add(Section, ControlType.Text, "已使用22%");
                Add(Section, ControlType.Text, "Claude Code：100%");
            }
            public UsageDesktopReader.Node Add(UsageDesktopReader.Node parent, ControlType type, string name)
            {
                var node = new UsageDesktopReader.Node { Parent = parent, Type = type, Name = name };
                Nodes.Add(node); return node;
            }
            public UsageHistoryResult Read() { return UsageDesktopReader.Parse(Nodes, "test-profile", "test-account", At, Section); }
        }
        static void Check(bool condition, string label)
        { if (!condition) throw new Exception("Usage desktop fixture failed: " + label); passed++; }
        public static int Run(string temporaryRoot)
        {
            passed = 0;
            var settings = new Fixture(true);
            UsageSnapshot value = settings.Read().Snapshot;
            Check(value != null && value.FiveHour.UsedPercent == 100 && value.Weekly.UsedPercent == 22, "actual settings dialog named meters");
            Check(value.Source == UsageSource.DesktopUi && value.ProfileId == "test-profile" && value.AccountId == "test-account" && value.ObservedAt == At, "verified observation identity retained");
            Check(value.FiveHour.ResetText == "周一00:30 重置" && value.Weekly.ResetText == "星期日10:00 重置" && !value.Weekly.ResetsAt.HasValue, "exact reset phrases without guessed date");
            Check(value.Weekly.UsedPercent != 100, "product breakdown percentage is not weekly quota");
            var popup = new Fixture(false);
            value = popup.Read().Snapshot;
            Check(value != null && value.FiveHour.UsedPercent == 100 && value.Weekly.UsedPercent == 22, "native Code popup recognized");
            value = UsageDesktopReader.Parse(popup.Nodes, "p", "a", At, null).Snapshot;
            Check(value != null && value.FiveHour.UsedPercent == 100 && value.Weekly == null, "native footer alone never invents weekly quota");
            var current = new Fixture(false);
            current.Button.Name = "用量：5 小时限额的 87%18:40 重置";
            value = UsageDesktopReader.Parse(current.Nodes, "p", "a", At, null).Snapshot;
            Check(value != null && value.FiveHour.UsedPercent == 87 && value.FiveHour.ResetText == "18:40 重置" && value.Weekly == null,
                "observed compact footer preserves 87 percent used and time-only reset");
            current.Five.Percent = 87; current.Week.Percent = 84;
            current.Nodes.First(n => n.Name == "周一00:30 重置").Name = "18:40 重置";
            current.Nodes.First(n => n.Name == "星期日10:00 重置").Name = "周五22:00 重置";
            current.Nodes.First(n => n.Name == "已使用100%").Name = "已使用87%";
            current.Nodes.First(n => n.Name == "已使用22%").Name = "已使用84%";
            value = current.Read().Snapshot;
            Check(value != null && value.FiveHour.UsedPercent == 87 && value.Weekly.UsedPercent == 84 &&
                value.FiveHour.ResetText == "18:40 重置" && value.Weekly.ResetText == "周五22:00 重置",
                "observed popup keeps distinct 87 and 84 used values with their own resets");
            current.Five.Percent = 88;
            current.Nodes.First(n => n.Name == "已使用87%").Name = "已使用88%";
            UsageSnapshot updated = current.Read().Snapshot;
            Check(updated.FiveHour.UsedPercent == 88 && updated.Weekly.UsedPercent == 84 && value.FiveHour.UsedPercent == 87,
                "next observation reads current meters without mutating or reusing the previous snapshot");
            var weeklyFooter = new Fixture(false);
            weeklyFooter.Button.Name = "用量：每周 · 所有模型：43%周日10:00 重置";
            value = UsageDesktopReader.Parse(weeklyFooter.Nodes, "p", "a", At, null).Snapshot;
            Check(value != null && value.FiveHour == null && value.Weekly.UsedPercent == 43 && value.Weekly.ResetText == "周日10:00 重置",
                "observed weekly footer supplies only weekly all-models usage");
            weeklyFooter.Week.Percent = 43;
            weeklyFooter.Nodes.First(n => n.Name == "已使用22%").Name = "已使用43%";
            value = weeklyFooter.Read().Snapshot;
            Check(value != null && value.FiveHour.UsedPercent == 100 && value.Weekly.UsedPercent == 43,
                "weekly native footer also verifies the complete Code usage popup");
            weeklyFooter.Button.Name = "用量：每周 · Sonnet：43%周日10:00 重置";
            Check(weeklyFooter.Read().Snapshot == null, "model-specific weekly footer cannot stand for all-models usage");
            weeklyFooter.Button.Name = "用量：每周 · 所有模型：43%周日10:00 重置";
            weeklyFooter.Add(weeklyFooter.Main, ControlType.Button, "用量：5 小时限额的 87%18:40 重置");
            Check(weeklyFooter.Read().Snapshot == null, "two competing native footer controls remain ambiguous");
            var notStarted = new Fixture(false);
            notStarted.Button.Name = "用量：每周 · 所有模型：43%周日10:00 重置";
            notStarted.Five.Percent = 0; notStarted.Week.Percent = 43;
            var startNote = notStarted.Nodes.First(n => n.Name == "周一00:30 重置");
            startNote.Name = "从您发送第一条消息时开始计算";
            notStarted.Nodes.First(n => n.Name == "已使用100%").Name = "已使用0%";
            notStarted.Nodes.First(n => n.Name == "已使用22%").Name = "已使用43%";
            notStarted.Nodes.First(n => n.Name == "星期日10:00 重置").Name = "周日10:00 重置";
            value = notStarted.Read().Snapshot;
            Check(value != null && value.FiveHour.UsedPercent == 0 && value.Weekly.UsedPercent == 43,
                "unused five-hour session and weekly quota both read from native popup");
            Check(value.FiveHour.ResetText == "从您发送第一条消息时开始计算" && !value.FiveHour.ResetsAt.HasValue &&
                UsageDisplay.ResetDescription(value.FiveHour, At) == "从您发送第一条消息时开始计算",
                "not-started explanation retained without inventing a reset date");
            UsageSnapshot restored = UsageParser.Parse("{\"five_hour\":{\"utilization\":0,\"reset_text\":\"从您发送第一条消息时开始计算\"}}", "p", "a", UsageSource.DesktopUi, At);
            Check(restored.FiveHour.ResetText == value.FiveHour.ResetText && !restored.FiveHour.ResetsAt.HasValue,
                "not-started explanation survives the cache parser");
            notStarted.Five.Percent = 1;
            value = notStarted.Read().Snapshot;
            Check(value.FiveHour.UsedPercent == 1 && value.FiveHour.ResetText == null && value.Weekly.UsedPercent == 43,
                "nonzero session drops its contradictory first-message caption only");
            notStarted.Five.Percent = 0;
            startNote.Name = "其他未经核验的开始说明";
            Check(notStarted.Read().Snapshot.FiveHour.ResetText == null && UsageParser.ResetPhrase(startNote.Name) == null,
                "arbitrary start explanation cannot replace a reset");
            popup.Doc.Url = "https://claude.ai/chat/example";
            Check(popup.Read().Snapshot == null, "chat content cannot imitate native quota UI");
            popup.Doc.Url = "https://other.example/epitaxy";
            Check(popup.Read().Snapshot == null, "other domain refused");
            popup.Doc.Url = "https://claude.ai.evil.example/epitaxy";
            Check(popup.Read().Snapshot == null, "lookalike origin refused");
            popup.Doc.Url = "https://claude.ai/epitaxy";
            popup.Button.Type = ControlType.Text;
            Check(popup.Read().Snapshot == null, "plain text footer imitation refused");
            popup.Button.Type = ControlType.Button;
            popup.Button.Parent = popup.Doc;
            Check(popup.Read().Snapshot == null, "usage control outside main refused");
            popup.Button.Parent = popup.Main;
            popup.Nodes.RemoveAll(n => n.Type == ControlType.Edit);
            Check(popup.Read().Snapshot == null, "Code composer identity required");

            settings.Section.Name = "other dialog";
            Check(settings.Read().Snapshot == null, "embedded settings requires settings dialog");
            settings.Section.Name = "设置";
            settings.Week.Name = "Unrelated meter";
            Check(settings.Read().Snapshot.Weekly == null && settings.Read().Snapshot.FiveHour.UsedPercent == 100, "unrelated meter cannot supply weekly quota");
            settings.Week.Name = "本周";
            var clone = settings.Add(settings.Section, ControlType.ProgressBar, "本周"); clone.Meter = true; clone.Percent = 99;
            Check(settings.Read().Snapshot.Weekly == null && settings.Read().Snapshot.FiveHour.UsedPercent == 100, "duplicate named meters refused");
            settings.Nodes.Remove(clone);
            settings.Week.Percent = 101;
            Check(settings.Read().Snapshot.Weekly == null && settings.Read().Snapshot.FiveHour.UsedPercent == 100, "invalid range refused");
            settings.Week.Percent = 22;
            settings.Nodes.RemoveAll(n => n.Name == "星期日10:00 重置");
            value = settings.Read().Snapshot;
            Check(value.FiveHour.ResetText == "周一00:30 重置" && value.Weekly.UsedPercent == 22 && value.Weekly.ResetText == null, "missing weekly reset does not reuse session reset");
            var direct = new Fixture(true); direct.Doc.Url = "https://claude.ai/settings/usage";
            Check(direct.Read().Snapshot != null, "exact standalone settings URL accepted");
            Check(!UsageDesktopReader.SettingsUrl("https://claude.ai/chat/example#settings/usage") && !UsageDesktopReader.SettingsUrl("https://claude.ai/epitaxy#settings/usage-extra"), "fragment settings match is exact and Code scoped");
            Check(!UsageDesktopReader.CodeUrl("http://claude.ai/epitaxy") && !UsageDesktopReader.CodeUrl("https://claude.ai:444/epitaxy"), "unsafe origin or port refused");
            NewAccountCaptions();
            TraditionalChineseControls();
            return passed;
        }

        static void TraditionalChineseControls()
        {
            var f = new Fixture(false);
            f.Nodes.Single(n => n.Type == ControlType.Edit).Name = "提示詞";
            f.Button.Name = "使用量：5 小時限制的 32% 於 下午8:30 重設";
            var live = UsageDesktopReader.Parse(f.Nodes, "p", "a", At, null).Snapshot;
            Check(live != null && live.FiveHour.UsedPercent == 32 && live.FiveHour.ResetText == "於 下午8:30 重設" && live.Weekly == null,
                "observed Traditional Chinese Code footer and composer publish only their own limit");
            f.Button.Name = "\u200e使用量：每週 · 所有模型：51% 於 星期五\u202f下午8:30 重設";
            live = UsageDesktopReader.Parse(f.Nodes, "p", "a", At, null).Snapshot;
            Check(live != null && live.Weekly.UsedPercent == 51 && live.Weekly.ResetText == "於 星期五 下午8:30 重設" && live.FiveHour == null,
                "Traditional Chinese weekly footer keeps its own clock across localized direction and space marks");
            f.Button.Name = "使用量：每週 · Opus：51% 於 星期五 下午8:30 重設";
            Check(UsageDesktopReader.Parse(f.Nodes, "p", "a", At, null).Snapshot == null,
                "Traditional Chinese model-only footer does not stand for the all-model limit");
            f.Button.Name = "查看使用量限制"; f.Section.Name = "使用量限制"; f.Section.Type = ControlType.Group;
            f.Nodes.Single(n => n.Heading).Name = "使用量";
            f.Nodes.First(n => n.Name == "5 小时限额").Name = f.Five.Name = "5 小時限制";
            f.Nodes.First(n => n.Name == "每周 · 所有模型").Name = f.Week.Name = "每週 · 所有模型";
            f.Nodes.First(n => n.Name == "周一00:30 重置").Name = "於 下午8:30 重設";
            f.Nodes.First(n => n.Name == "星期日10:00 重置").Name = "於 週日 上午10:00 重設";
            live = f.Read().Snapshot;
            Check(live != null && live.FiveHour.ResetText == "於 下午8:30 重設" && live.Weekly.ResetText == "於 週日 上午10:00 重設",
                "Traditional Chinese native usage popup reads both labeled rows independently");
            f.Doc.Url = "https://claude.ai/epitaxy#settings/usage";
            f.Section.Name = "設定"; f.Nodes.Single(n => n.Heading).Name = "方案使用量限制";
            f.Nodes.First(n => n.Name == "每週 · 所有模型").Name = f.Week.Name = "本週";
            live = f.Read().Snapshot;
            Check(live != null && live.FiveHour.ResetText == "於 下午8:30 重設" && live.Weekly.UsedPercent == 22,
                "Traditional Chinese embedded settings dialog and heading are recognized");
            f.Section.Name = "其他"; Check(f.Read().Snapshot == null, "unrelated Traditional Chinese dialog stays ineligible");
        }

        static void NewAccountCaptions()
        {
            var f = new Fixture(true);
            f.Doc.Url = "https://claude.ai/settings/usage";
            f.Nodes.RemoveAll(n => n.Heading || n.Type == ControlType.Edit || n.Type == ControlType.Button);
            f.Nodes.First(n => n.Name == "当前会话").Name = f.Five.Name = "Current session";
            f.Nodes.First(n => n.Name == "本周").Name = f.Week.Name = "All models";
            var first = f.Nodes.First(n => n.Name == "周一00:30 重置");
            var weekly = f.Nodes.First(n => n.Name == "星期日10:00 重置");
            first.Name = weekly.Name = "Starts with your first message";
            f.Five.Percent = f.Week.Percent = 0;
            f.Nodes.RemoveAll(n => n.Name != null && n.Name.StartsWith("已使用"));
            f.Section = f.Doc;
            var sample = f.Read().Snapshot;
            Check(sample.FiveHour.ResetText == first.Name && sample.Weekly.ResetText == weekly.Name &&
                !sample.FiveHour.ResetsAt.HasValue && !sample.Weekly.ResetsAt.HasValue, "standalone settings exposes fresh account before first message without composer or heading");
            f.Nodes.Remove(first);
            f.Nodes.Insert(f.Nodes.IndexOf(f.Five) + 1, first);
            first.Name = "Resets at";
            var clock = f.Add(first.Parent, ControlType.Text, "4:30 PM");
            f.Nodes.Remove(clock);
            f.Nodes.Insert(f.Nodes.IndexOf(first) + 1, clock);
            sample = f.Read().Snapshot;
            Check(sample.FiveHour.ResetText == "Resets at 4:30 PM" && sample.Weekly.ResetText == weekly.Name, "post-meter split caption remains in its row");
            first.Name = "Resets tomorrow"; clock.Name = "\u200e at 4:30\u00a0PM";
            Check(f.Read().Snapshot.FiveHour.ResetText == "Resets tomorrow at 4:30 PM", "a complete first fragment keeps its additional time fragment");
            first.Name = "将于"; clock.Name = "\u200e13:45\u00a0重置。";
            Check(f.Read().Snapshot.FiveHour.ResetText == "将于 13:45 重置。", "official Chinese split clock handles direction marks and nonbreaking spaces");
            first.Name = "將於"; clock.Name = "\u200e13:45\u202f重置。";
            Check(f.Read().Snapshot.FiveHour.ResetText == "將於 13:45 重置。", "traditional Chinese separated hour survives formatting");
            first.Name = "\u200e2小时\u00a015分钟"; clock.Name = "后重置";
            Check(f.Read().Snapshot.FiveHour.ResetText == "2小时 15分钟 后重置", "relative Chinese reset after split time-only node retains both units");
            f.Nodes.Remove(first);
            f.Nodes.Remove(clock);
            f.Nodes.RemoveAll(n => n.Type == ControlType.Text && n.Name == "Current session");
            var row = f.Add(f.Section, ControlType.Group, null);
            f.Five.Parent = row;
            clock.Parent = row; clock.Name = "10:00 重置"; f.Nodes.Add(clock);
            Check(f.Read().Snapshot.FiveHour.ResetText == clock.Name, "meter label alone and dedicated row supplies adjacent caption");
            clock.Name = "https://example.test/reset/23";
            Check(f.Read().Snapshot.FiveHour.ResetText == null, "URL cannot be stored as reset wording");
            clock.Name = "额度重置失败 错误 401";
            Check(f.Read().Snapshot.FiveHour.ResetText == null, "unrelated numeric message is not a reset time");
            f.Five.Description = "Resets tomorrow at 8:15 PM";
            Check(f.Read().Snapshot.FiveHour.ResetText == f.Five.Description, "direct accessible description works independently of sibling labels");

            var popup = new Fixture(false);
            popup.Nodes.RemoveAll(n => n.Heading || n.Type == ControlType.Hyperlink || n.Name == "周一00:30 重置");
            popup.Section.Type = ControlType.Group; popup.Section.Name = "Usage limits";
            popup.Button.Name = "Usage: 100% of 5-hour limit, Resets at 4:30 PM";
            popup.Nodes.First(n => n.Name == "每周 · 所有模型").Name = popup.Week.Name = "Weekly";
            var read = popup.Read().Snapshot;
            Check(read.FiveHour.ResetText == "Resets at 4:30 PM" && read.Weekly.ResetText == "星期日10:00 重置", "native footer fills only its same-percent popup meter");
            popup.Button.Name = "Usage: 42% of 5-hour limit, Resets at 4:30 PM";
            Check(popup.Read().Snapshot.FiveHour.ResetText == null, "disagreeing footer cannot supply a popup reset");
            popup.Button.Name = "View usage limits";
            read = popup.Read().Snapshot;
            Check(read.FiveHour.UsedPercent == 100 && read.Weekly.UsedPercent == 22, "native group and neutral footer identify compact quota popup");
            popup.Button.Name = "Usage: Weekly limit · All models: 0%, Starts with your first message";
            read = UsageDesktopReader.Parse(popup.Nodes, "p", "a", At, null).Snapshot;
            Check(read.Weekly.UsedPercent == 0 && read.Weekly.ResetText == "Starts with your first message", "English all-model weekly footer recognizes fresh-account caption");
            popup.Button.Name = "Usage: 0% of 5-hour limit";
            read = UsageDesktopReader.Parse(popup.Nodes, "p", "a", At, null).Snapshot;
            Check(read.FiveHour.UsedPercent == 0 && read.FiveHour.ResetText == null && read.Weekly == null, "footer may report percentage without any reset date");
            var a = new UsageWindow { Key = "five_hour", UsedPercent = 22 };
            var b = new UsageWindow { Key = "five_hour", UsedPercent = 22, ResetText = "16:30 重置" };
            var w = new UsageWindow { Key = "seven_day", UsedPercent = 56, ResetText = "周日22:00 重置" };
            var merged = UsageDesktopReader.MergeVisible(new[] { a, b, w });
            Check(merged.Count == 2 && merged.Single(x => x.Key == a.Key).ResetText == b.ResetText && a.ResetText == null, "two windows of same verified profile contribute matching independent observations");
            a.ResetText = "17:30 重置";
            Check(UsageDesktopReader.MergeVisible(new[] { a, b, w }).Single(x => x.Key == a.Key).ResetText == null, "ambiguous same-percent reset stays unknown");
            a.UsedPercent = 21;
            Check(UsageDesktopReader.MergeVisible(new[] { a, b, w }).Single().Key == w.Key, "conflicting windows cannot override independently verified weekly limit");
        }
    }
}
