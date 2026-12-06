using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Automation;

namespace ClaudeAccountSync
{
    // Passive public accessibility reads only. No focus, navigation, invocation, input, auth or IPC.
    static class UsageDesktopReader
    {
        internal sealed class Node
        {
            public AutomationElement Element;
            public Node Parent;
            public ControlType Type;
            public string Kind, Name, Url, Description;
            public bool Heading, Meter;
            public double? Percent;
            public int Depth;
        }
        sealed class Window
        {
            public IntPtr Handle;
            public int Pid;
            public DateTime StartedUtc;
        }
        const string FooterPercent = @"(?<used>\d{1,3}(?:\.\d+)?)\s*[%％]";
        const string FooterCaption = @"[\s,，·;；]*(?<caption>.{0,120})\z";
        static readonly Regex SessionFooter = new Regex(@"\A(?:用量\s*[:：]\s*5\s*小时限额的\s*" + FooterPercent +
            @"|使用量\s*[:：]\s*5\s*小時限制的\s*" + FooterPercent +
            @"|Usage\s*:\s*" + FooterPercent + @"\s+of\s+(?:the\s+)?5-hour limit)" + FooterCaption, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex WeekFooter = new Regex(@"\A(?:用量\s*[:：]\s*每周(?:限额)?\s*·\s*所有模型|使用量\s*[:：]\s*每週(?:限制)?\s*·\s*所有模型|Usage\s*:\s*Weekly(?: limit)?\s*·\s*all models)\s*[:：]\s*" +
            FooterPercent + FooterCaption, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex NeutralFooter = new Regex(@"\A(?:View usage limits|查看用量限额|查看使用限额|查看使用量限制|查看使用限制)(?:\s*·\s*(?:Plan|套餐|方案)\s*\d{1,3}%?)?\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly string[] SettingsLabels = { "设置", "設定", "Settings" };
        static readonly string[] PromptLabels = { "提示词", "提示詞", "Prompt" };
        static readonly string[] SessionLabels = { "当前会话", "5 小时限额", "目前工作階段", "目前的工作階段", "5 小時限制", "Current session", "5-hour limit" };
        static readonly string[] WeeklyLabels = { "本周", "每周", "每周 · 所有模型", "每周限额 · 所有模型", "本週", "每週", "每週 · 所有模型", "每週限制 · 所有模型", "所有模型", "This week", "Weekly", "Weekly · all models", "Weekly limit · All models", "All models" };
        static readonly string[] SettingsHeadings = { "您的用量", "用量", "套餐使用限额", "您的使用限额", "您的使用量", "使用量", "方案使用量限制", "您的使用量限制", "Your usage", "Plan usage limits", "Your usage limits", "Usage" };
        static readonly string[] PopupHeadings = { "用量", "用量限额", "使用限额", "使用量", "使用量限制", "使用限制", "Usage", "Usage limits" };
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
        delegate bool WindowVisitor(IntPtr handle, IntPtr state);
        [DllImport("user32.dll")] static extern bool EnumWindows(WindowVisitor visitor, IntPtr state);

        public static UsageHistoryResult Read(Engine engine, Profile profile)
        {
            try
            {
                string account = engine.ActiveAccount(profile);
                if (account == null) return Missing("账号未登录，无法读取用量页面");
                List<Window> windows = FindWindows(profile);
                if (windows.Count == 0) return Missing("打开此账号的 Claude 用量页，可读取额度及重置说明");
                var samples = new Dictionary<Window, UsageHistoryResult>();
                var observedAt = DateTimeOffset.UtcNow;
                foreach (Window window in windows)
                {
                    try
                    {
                        UsageHistoryResult result = ReadVisibleWindow(window, profile.Id, account, observedAt);
                        if (result.Snapshot != null) samples.Add(window, result);
                    }
                    catch (Exception ex) { if (!PageUnavailable(ex)) throw; }
                }
                if (samples.Count == 0) return Missing("未找到可核验的 Claude 用量页面");
                // Recheck the HWND, owning process lifetime, profile and account after passive UIA reads.
                List<Window> after = FindWindows(profile);
                var stable = samples.Where(s => after.Any(w => w.Handle == s.Key.Handle && w.Pid == s.Key.Pid &&
                    w.StartedUtc == s.Key.StartedUtc)).Select(s => s.Value).ToList();
                if (stable.Count == 0 || !string.Equals(account, engine.ActiveAccount(profile), StringComparison.OrdinalIgnoreCase))
                    return Missing("Claude 窗口或账号正在变更，未更新额度");
                if (stable.Count == 1) return stable[0];
                var merged = MergeVisible(stable.SelectMany(s => s.Snapshot.Windows));
                if (merged.Count == 0) return Missing("同一账号的用量窗口显示不同数值，等待下一次读取");
                return new UsageHistoryResult { Snapshot = new UsageSnapshot { ProfileId = profile.Id, AccountId = account,
                    Source = UsageSource.DesktopUi, ObservedAt = observedAt, Windows = merged }, Message = "读取自此账号当前显示的 Claude 用量控件" };
            }
            catch (Exception ex)
            {
                if (!PageUnavailable(ex)) throw;
                return Missing("Claude 用量页面暂时无法读取；已有记录保留");
            }
        }

        static bool PageUnavailable(Exception ex)
        {
            return ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException ||
                ex is InvalidOperationException || ex is ElementNotAvailableException || ex is COMException ||
                ex is System.ComponentModel.Win32Exception || ex is FormatException;
        }

        static UsageHistoryResult ReadVisibleWindow(Window window, string profileId, string account, DateTimeOffset observedAt)
        {
            List<Node> nodes = Capture(window.Handle);
            var documents = nodes.Where(n => n.Type == ControlType.Document && (SettingsUrl(n.Url) || CodeUrl(n.Url))).ToList();
            if (documents.Count != 1) return Missing("未找到可核验的 Claude 用量页面");
            Node document = documents[0];
            Node section = IsEmbeddedSettings(document.Url) ? FindNamedSection(document, nodes, SettingsLabels) :
                DirectSettingsUrl(document.Url) ? document : FindNamedSection(document, nodes, PopupHeadings);
            if (section != null) PopulateSection(section, nodes);
            return Parse(nodes, profileId, account, observedAt, section);
        }

        internal static List<UsageWindow> MergeVisible(IEnumerable<UsageWindow> samples)
        {
            var merged = new List<UsageWindow>();
            foreach (var group in samples.GroupBy(w => w.Key))
            {
                var first = group.First();
                if (group.Any(w => w.UsedPercent != first.UsedPercent)) continue;
                var captions = group.Select(w => w.ResetText).Where(s => s != null).Distinct().ToList();
                merged.Add(new UsageWindow { Key = first.Key, Label = first.Label, UsedPercent = first.UsedPercent,
                    ResetText = captions.Count == 1 ? captions[0] : null });
            }
            return merged;
        }

        static List<Window> FindWindows(Profile profile)
        {
            var instances = App.Instances().Where(i => App.Belongs(i, profile)).ToDictionary(i => i.Pid);
            var windows = new List<Window>();
            if (instances.Count > 0) EnumWindows(delegate(IntPtr hwnd, IntPtr unused)
            {
                uint owner;
                Instance instance;
                if (GetWindowThreadProcessId(hwnd, out owner) != 0 && instances.TryGetValue((int)owner, out instance) &&
                    IsWindowVisible(hwnd) && !IsIconic(hwnd))
                    windows.Add(new Window { Handle = hwnd, Pid = instance.Pid, StartedUtc = instance.StartedUtc });
                return true;
            }, IntPtr.Zero);
            return windows;
        }

        static string Value(AutomationElement element)
        {
            object value = element.GetCurrentPropertyValue(ValuePattern.ValueProperty, true);
            if (value is string) return (string)value;
            return null;
        }

        static List<Node> Capture(IntPtr handle)
        {
            var nodes = new List<Node>();
            var pending = new Stack<Node>();
            pending.Push(new Node { Element = AutomationElement.FromHandle(handle) });
            TreeWalker walker = TreeWalker.ControlViewWalker;
            var watch = Stopwatch.StartNew();
            while (pending.Count != 0)
            {
                if (nodes.Count + pending.Count > 4000 || watch.ElapsedMilliseconds > 2500)
                    throw new IOException("Accessibility view too large");
                Node node = pending.Pop();
                if (node.Depth > 50) throw new IOException("Accessibility view too deep");
                var info = node.Element.Current;
                if (info.IsOffscreen) continue;
                node.Type = info.ControlType; node.Kind = info.LocalizedControlType;
                object heading = node.Element.GetCurrentPropertyValue(AutomationElement.HeadingLevelProperty, true);
                if (heading is int || (heading != null && heading.GetType().IsEnum))
                { int level = Convert.ToInt32(heading); node.Heading = level >= 80051 && level <= 80059; }
                node.Heading |= node.Kind == "标题" || node.Kind == "標題" || string.Equals(node.Kind, "heading", StringComparison.OrdinalIgnoreCase);
                // Do not fetch chat paragraphs, messages, group text or drafts during discovery.
                if (node.Type == ControlType.Button || node.Type == ControlType.Edit || node.Type == ControlType.Hyperlink || node.Heading)
                    node.Name = info.Name;
                if (node.Type == ControlType.Document || node.Type == ControlType.Hyperlink) node.Url = Value(node.Element);
                nodes.Add(node);
                var children = new List<Node>();
                for (AutomationElement child = walker.GetFirstChild(node.Element); child != null; child = walker.GetNextSibling(child))
                {
                    if (nodes.Count + pending.Count + children.Count > 4000 || watch.ElapsedMilliseconds > 2500)
                        throw new IOException("Accessibility view too large");
                    children.Add(new Node { Element = child, Parent = node, Depth = node.Depth + 1 });
                }
                for (int i = children.Count - 1; i >= 0; i--) pending.Push(children[i]);
            }
            return nodes;
        }

        static Node FindNamedSection(Node document, List<Node> nodes, params string[] labels)
        {
            var condition = new OrCondition(labels.Select(s => (Condition)new PropertyCondition(AutomationElement.NameProperty, s)).ToArray());
            var matches = document.Element.FindAll(TreeScope.Descendants, condition);
            var candidates = new List<Node>();
            foreach (AutomationElement element in matches)
            {
                Node node = nodes.FirstOrDefault(n => Automation.Compare(n.Element, element));
                if (node == null || node.Type == ControlType.Text || node.Type == ControlType.Button || node.Heading) continue;
                node.Name = node.Element.Current.Name;
                // Accept the native named popup even when it exposes only meters and no separate heading.
                if (nodes.Any(n => n != node && Below(n, node) && n.Heading &&
                    (IsLabel(n.Name, SettingsHeadings) || IsLabel(n.Name, PopupHeadings))) ||
                    ((SettingsUrl(document.Url) || (node.Type == ControlType.Group && IsLabel(node.Name, PopupHeadings))) &&
                     nodes.Any(n => Below(n, node) && IsMeterControl(n))))
                    candidates.Add(node);
            }
            // Nested aliases of the same section are permitted only if there is a unique outer container.
            candidates = candidates.Where(n => !candidates.Any(p => p != n && Below(n, p))).ToList();
            return candidates.Count == 1 ? candidates[0] : null;
        }

        static void PopulateSection(Node section, List<Node> nodes)
        {
            foreach (Node node in nodes.Where(n => Below(n, section)))
            {
                if (node.Type == ControlType.Text || IsMeterControl(node))
                    node.Name = node.Element.Current.Name;
                bool recognized = IsLabel(node.Name, SessionLabels) || IsLabel(node.Name, WeeklyLabels);
                if (!recognized || node.Type == ControlType.Text || node.Heading) continue;
                object pattern;
                if (node.Element.TryGetCurrentPattern(RangeValuePattern.Pattern, out pattern))
                {
                    var range = ((RangeValuePattern)pattern).Current;
                    if (range.Minimum == 0 && range.Maximum == 100 && ValidPercent(range.Value))
                    { node.Meter = true; node.Percent = range.Value; }
                }
                if (!node.Meter && IsMeterControl(node))
                {
                    double percent;
                    if (double.TryParse((Value(node.Element) ?? "").Trim().TrimEnd('%'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out percent) && ValidPercent(percent))
                    { node.Meter = true; node.Percent = percent; }
                }
                if (node.Meter) node.Description = node.Element.Current.HelpText;
            }
        }

        internal static UsageHistoryResult Parse(List<Node> nodes, string profileId, string account, DateTimeOffset observedAt, Node section)
        {
            var documents = nodes.Where(n => n.Type == ControlType.Document && (SettingsUrl(n.Url) || CodeUrl(n.Url))).ToList();
            if (documents.Count != 1) return Missing("页面身份未核验，未读取额度");
            Node document = documents[0];
            bool settings = SettingsUrl(document.Url);
            Node main = nodes.FirstOrDefault(n => Below(n, document) && (n.Kind == "主要" || n.Kind == "main"));
            var buttons = nodes.Where(n => n.Type == ControlType.Button && main != null && Below(n, main) &&
                (ReadFooter(n.Name) != null || (n.Name != null && n.Name.Length <= 180 && NeutralFooter.IsMatch(CaptionText(n.Name))))).ToList();
            bool codeControls = CodeUrl(document.Url) && main != null &&
                nodes.Any(n => Below(n, main) && n.Type == ControlType.Edit && IsLabel(n.Name, PromptLabels)) && buttons.Count == 1;
            if (!settings && !codeControls) return Missing("未找到 Claude 原生额度控件");
            if (section != null && Below(section, document))
            {
                bool heading = nodes.Any(n => Below(n, section) && n.Heading &&
                    IsLabel(n.Name, settings ? SettingsHeadings : PopupHeadings));
                bool link = nodes.Any(n => Below(n, section) && n.Type == ControlType.Hyperlink && DirectSettingsUrl(n.Url));
                bool nativeGroup = !settings && section.Type == ControlType.Group && IsLabel(section.Name, PopupHeadings);
                bool embeddedDialog = !IsEmbeddedSettings(document.Url) || IsLabel(section.Name, SettingsLabels);
                bool settingsSurface = settings && (section == document && DirectSettingsUrl(document.Url) || IsEmbeddedSettings(document.Url));
                if (embeddedDialog && (settingsSurface || (heading && (settings || link)) || nativeGroup))
                {
                    List<Node> data = nodes.Where(n => Below(n, section)).ToList();
                    UsageWindow five = ReadWindow(data, SessionLabels, "five_hour", "5 小时");
                    UsageWindow week = ReadWindow(data, WeeklyLabels, "seven_day", "周额度");
                    var windows = new[] { five, week }.Where(w => w != null).ToList();
                    if (!settings && codeControls)
                    {
                        UsageWindow footer = ReadFooter(buttons[0].Name);
                        if (footer != null)
                        {
                            UsageWindow same = windows.FirstOrDefault(w => w.Key == footer.Key);
                            if (same == null) windows.Add(footer);
                            else if (same.UsedPercent == footer.UsedPercent && same.ResetText == null) same.ResetText = footer.ResetText;
                        }
                    }
                    if (windows.Count > 0)
                    {
                        return new UsageHistoryResult { Snapshot = new UsageSnapshot { ProfileId = profileId, AccountId = account,
                            Source = UsageSource.DesktopUi, ObservedAt = observedAt, Windows = windows },
                            Message = "读取自此账号当前显示的 Claude 用量控件，重置说明按页面原文显示" };
                    }
                }
            }
            // Claude may display either limit in its native footer. Its explicit label decides
            // which window is observed; the other limit must never be inferred from this value.
            if (!settings && codeControls)
            {
                UsageWindow footer = ReadFooter(buttons[0].Name);
                if (footer != null)
                    return new UsageHistoryResult { Snapshot = new UsageSnapshot { ProfileId = profileId, AccountId = account,
                        Source = UsageSource.DesktopUi, ObservedAt = observedAt, Windows = new List<UsageWindow> { footer } },
                        Message = footer.Key == "seven_day" ? "读取自 Claude Code 周额度按钮；打开用量弹窗可读取 5 小时额度" :
                            "读取自 Claude Code 用量按钮；打开用量弹窗可读取周额度" };
            }
            return Missing("当前页面未提供可完整核验的额度控件");
        }

        static UsageWindow ReadWindow(List<Node> nodes, string[] labels, string key, string label)
        {
            var meters = nodes.Where(n => (n.Meter || IsMeterControl(n)) && IsLabel(n.Name, labels)).ToList();
            if (meters.Count != 1 || !meters[0].Meter || !meters[0].Percent.HasValue || !ValidPercent(meters[0].Percent.Value)) return null;
            Node meter = meters[0];
            var result = new UsageWindow { Key = key, Label = label, UsedPercent = meter.Percent };
            // Prefer the caption directly associated with this meter (e.g. aria-describedby).
            result.ResetText = CheckedReset(meter.Description, meter.Percent.Value);
            if (result.ResetText != null) return result;

            // UIA may flatten a quota row: find its own heading, then read both sides of the
            // meter. Stop at the first unrelated text or different meter, including model rows.
            int at = nodes.IndexOf(meter), start = at;
            for (int i = at - 1; i >= 0; i--)
            {
                Node n = nodes[i];
                if (IsMeterControl(n) || n.Meter) break;
                if (string.IsNullOrWhiteSpace(n.Name)) continue;
                if (IsLabel(n.Name, labels)) { start = i; break; }
                if (!CaptionPart(n)) break;
            }
            if (start == at)
            {
                // Some versions expose the accessible label only on the meter itself.
                // Use an isolated single-meter row, never an unlabelled page-wide span.
                if (meter.Parent == null || meter.Parent == nodes[0]) return result;
                var row = nodes.Where(n => n != meter.Parent && Below(n, meter.Parent)).ToList();
                if (row.Any(n => n != meter && (IsMeterControl(n) || n.Meter ||
                    (!string.IsNullOrWhiteSpace(n.Name) && !CaptionPart(n))))) return result;
                nodes = row;
                start = -1;
            }
            Node rowParent = start >= 0 && Below(nodes[start], meter.Parent) ? meter.Parent : null;
            var fragments = new List<string>();
            for (int i = start + 1; i < nodes.Count; i++)
            {
                Node n = nodes[i];
                if (rowParent != null && !Below(n, rowParent)) break;
                if (n == meter || (string.IsNullOrWhiteSpace(n.Name) && !IsMeterControl(n))) continue;
                if (!CaptionPart(n)) break;
                if (!n.Name.Contains("%") && !n.Name.Contains("％")) fragments.Add(CaptionText(n.Name));
            }
            var resets = fragments.Select(s => CheckedReset(s, meter.Percent.Value)).Where(s => s != null).Distinct().ToList();
            if (fragments.Count > 1 && fragments.Count <= 4 && fragments.Count(s => UsageParser.ResetPhrase(s) != null) == 1)
                result.ResetText = CheckedReset(string.Join(" ", fragments), meter.Percent.Value);
            if (result.ResetText == null && resets.Count == 1) result.ResetText = resets[0];
            return result;
        }

        static bool IsMeterControl(Node n)
        {
            return n.Type == ControlType.ProgressBar || n.Kind == "计量条" || n.Kind == "計量條" || n.Kind == "計量表" ||
                n.Kind == "meter" || n.Kind == "进度条" || n.Kind == "進度條" || n.Kind == "進度列";
        }

        // Only quota timing vocabulary is eligible for a stored caption, including split UIA text.
        static readonly Regex TimeFragment = new Regex(@"\A(?>[\d\s:：.,，。()/+\-–·]|" +
            @"resets?|at|in|on|today|tomorrow|next|and|january|february|march|april|may|june|july|august|september|october|november|december|" +
            @"jan|feb|mar|apr|jun|jul|aug|sept?|oct|nov|dec|mon(?:day)?|tue(?:sday)?|wed(?:nesday)?|thu(?:rsday)?|fri(?:day)?|sat(?:urday)?|sun(?:day)?|" +
            @"hours?|hrs?|minutes?|mins?|seconds?|secs?|days?|am|pm|h|m|s|UTC|GMT|" +
            @"重置|重設|重设|星期|礼拜|禮拜|週|周|[一二三四五六七八九十零〇两兩]|今日|明日|今天|明天|上午|下午|凌晨|中午|晚上|早上|" +
            @"時間|时间|小時|小时|分鐘|分钟|剩余|剩餘|[年月日号號天點点時时分秒于於在後后为為還还将將])+\z",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        static string CaptionText(string text)
        { return text.Replace('\u00a0', ' ').Replace('\u202f', ' ').Replace("\u200e", "").Replace("\u200f", "").Trim(); }
        static bool CaptionPart(Node n)
        {
            if (n.Type != ControlType.Text || n.Heading || string.IsNullOrWhiteSpace(n.Name) || n.Name.Length > 120) return false;
            string part = CaptionText(n.Name);
            return CheckedReset(part, 0) != null || TimeFragment.IsMatch(part) ||
                Regex.IsMatch(part, @"\A(?:(?:已使用|已用)\s*)?\d{1,3}(?:\.\d+)?\s*[%％](?:\s+used)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        static string CheckedReset(string text, double used)
        {
            string phrase = UsageParser.ResetPhrase(text);
            if (phrase == null) return null;
            if (UsageParser.FirstMessageReset(phrase)) return used == 0 ? phrase : null;
            // A caption reduced to a bare "Resets at" node needs the actual time sibling.
            return TimeFragment.IsMatch(phrase) && Regex.IsMatch(phrase, @"\d|today|tomorrow|mon|tue|wed|thu|fri|sat|sun|今天|明天|[周週][一二三四五六日天]|星期[一二三四五六日天]",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ? phrase : null;
        }

        static UsageWindow ReadFooter(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 180) return null;
            string stripped = CaptionText(name);
            Match match = SessionFooter.Match(stripped);
            bool weekly = !match.Success;
            if (weekly) match = WeekFooter.Match(stripped);
            double used;
            if (!match.Success || !double.TryParse(match.Groups["used"].Value, NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out used) || !ValidPercent(used)) return null;
            string caption = match.Groups["caption"].Value.Trim(), reset = CheckedReset(caption, used);
            if (caption.Length > 0 && reset == null) return null;
            return new UsageWindow { Key = weekly ? "seven_day" : "five_hour", Label = weekly ? "周额度" : "5 小时",
                UsedPercent = used, ResetText = reset };
        }
        static bool IsLabel(string name, IEnumerable<string> labels)
        { return !string.IsNullOrWhiteSpace(name) && name.Length <= 120 && labels.Contains(CaptionText(name), StringComparer.OrdinalIgnoreCase); }
        static bool ValidPercent(double n) { return !double.IsNaN(n) && !double.IsInfinity(n) && n >= 0 && n <= 100; }
        static bool Below(Node node, Node ancestor)
        { for (Node p = node; p != null; p = p.Parent) if (object.ReferenceEquals(p, ancestor)) return true; return false; }
        internal static bool DirectSettingsUrl(string url)
        { Uri u; return ClaudeUrl(url, out u) && u.AbsolutePath.TrimEnd('/') == "/settings/usage" && string.IsNullOrEmpty(u.Fragment); }
        internal static bool IsEmbeddedSettings(string url)
        { Uri u; return ClaudeUrl(url, out u) && (u.AbsolutePath.TrimEnd('/') == "/epitaxy" || u.AbsolutePath.StartsWith("/epitaxy/", StringComparison.Ordinal)) && u.Fragment == "#settings/usage"; }
        internal static bool SettingsUrl(string url) { return DirectSettingsUrl(url) || IsEmbeddedSettings(url); }
        internal static bool CodeUrl(string url)
        { Uri u; return ClaudeUrl(url, out u) && (u.AbsolutePath.TrimEnd('/') == "/epitaxy" || u.AbsolutePath.StartsWith("/epitaxy/", StringComparison.Ordinal)) && string.IsNullOrEmpty(u.Fragment); }
        static bool ClaudeUrl(string url, out Uri uri)
        { return Uri.TryCreate(url, UriKind.Absolute, out uri) && uri.Scheme == "https" && string.Equals(uri.Host, "claude.ai", StringComparison.OrdinalIgnoreCase) && uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo); }
        static UsageHistoryResult Missing(string message) { return new UsageHistoryResult { Message = message }; }
    }
}
