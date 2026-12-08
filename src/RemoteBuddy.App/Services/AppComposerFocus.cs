// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using RemoteBuddy.Core.Diagnostics;

namespace RemoteBuddy.App.Services;

internal readonly record struct AppFocusTarget(nint Window, uint ProcessId, string IntegrationId);

internal enum AppFocusResult
{
    ExistingInput,
    ComposerFocused,
    ComposerUnavailable,
    ForegroundChanged,
    TimedOut
}

internal interface IAppComposerFocus
{
    AppFocusTarget? Capture(IReadOnlyDictionary<string, bool>? enabledIntegrations);
    AppFocusTarget? CaptureForegroundForExplicitFocus() => null;
    bool IsForeground(AppFocusTarget target);
    Task<AppFocusResult> FocusAsync(AppFocusTarget target, Func<bool> isVoiceLive, CancellationToken cancellationToken);
}

internal sealed class AppComposerFocus : IAppComposerFocus
{
    internal static readonly TimeSpan FocusTimeout = TimeSpan.FromMilliseconds(350);
    private const int MaximumElements = 180;
    private const int MaxCachedWindows = 16;
    private int _findingComposer;
    private readonly object _cacheLock = new();
    private readonly Dictionary<(nint Window, uint ProcessId), (AutomationElement Element, string IntegrationId)> _composerCache = new();

    private static readonly Dictionary<string, string> ProcessIntegrations = new(StringComparer.OrdinalIgnoreCase)
    {
        ["WeChat"] = "wechat",
        ["Weixin"] = "wechat",
        ["Antigravity"] = "antigravity",
        ["Antigravity Agent"] = "antigravity",
        ["ChatGPT"] = "chatgpt",
        ["Claude"] = "claude",
        ["DeepSeek"] = "deepseek",
        ["DeepSeek Harness"] = "deepseek",
        ["WorkBuddy"] = "workbuddy",
        ["WorkBuddy-app"] = "workbuddy"
    };

    public AppFocusTarget? Capture(IReadOnlyDictionary<string, bool>? enabledIntegrations) =>
        CaptureInternal(enabledIntegrations, ignoreIntegrationFilter: false);

    public AppFocusTarget? CaptureForegroundForExplicitFocus() =>
        CaptureInternal(null, ignoreIntegrationFilter: true);

    private static AppFocusTarget? CaptureInternal(
        IReadOnlyDictionary<string, bool>? enabledIntegrations,
        bool ignoreIntegrationFilter)
    {
        if (!ignoreIntegrationFilter && (enabledIntegrations == null || !enabledIntegrations.Values.Any(enabled => enabled)))
            return null;
        nint window = GetForegroundWindow();
        if (window == 0 || GetWindowThreadProcessId(window, out uint processId) == 0 ||
            processId == Environment.ProcessId)
        {
            return null;
        }
        try
        {
            using var process = Process.GetProcessById((int)processId);
            string? id = GetIntegrationId(process.ProcessName);
            if (ignoreIntegrationFilter)
            {
                return new AppFocusTarget(window, processId, id ?? "generic");
            }
            return id != null && enabledIntegrations!.GetValueOrDefault(id)
                ? new AppFocusTarget(window, processId, id)
                : null;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    internal static string? GetIntegrationId(string processName) => ProcessIntegrations.GetValueOrDefault(processName);

    public bool IsForeground(AppFocusTarget target) =>
        GetForegroundWindow() == target.Window &&
        GetWindowThreadProcessId(target.Window, out uint processId) != 0 &&
        processId == target.ProcessId;

    public Task<AppFocusResult> FocusAsync(AppFocusTarget target, Func<bool> isVoiceLive, CancellationToken cancellationToken)
    {
        if (Interlocked.CompareExchange(ref _findingComposer, 1, 0) != 0)
            return Task.FromResult(AppFocusResult.ComposerUnavailable);

        // UI Automation providers can block. Keep their work off the UI thread and
        // allow only one outstanding traversal, including after a timeout.
        return Task.Run(() =>
        {
            try
            {
                return Focus(target, isVoiceLive, cancellationToken);
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or COMException or
                InvalidOperationException or UnauthorizedAccessException or ArgumentException)
            {
                AppLogger.Info($"Application integration provider error: app={target.IntegrationId}, type={ex.GetType().Name}, code=0x{ex.HResult:X8}", "AppComposerFocus");
                return AppFocusResult.ComposerUnavailable;
            }
            finally
            {
                Volatile.Write(ref _findingComposer, 0);
            }
        });
    }

    internal readonly record struct WorkBuddyEditCandidate(
        int Index,
        bool HasExplicitScore,
        bool HasComposerButton,
        double Bottom);

    private AppFocusResult Focus(AppFocusTarget target, Func<bool> isVoiceLive, CancellationToken cancellationToken)
    {
        var elapsed = Stopwatch.StartNew();
        AppFocusResult? CheckTarget()
        {
            if (cancellationToken.IsCancellationRequested || elapsed.Elapsed >= FocusTimeout || !isVoiceLive())
                return AppFocusResult.TimedOut;
            return IsForeground(target) ? null : AppFocusResult.ForegroundChanged;
        }

        if (CheckTarget() is { } beforeScan) return beforeScan;
        if (HasEditableFocus(out var existingFocus))
        {
            CacheExistingFocusIfComposer(target, existingFocus);
            return AppFocusResult.ExistingInput;
        }

        if (TryFocusCachedComposer(target, CheckTarget, elapsed) is { } cachedResult)
            return cachedResult;

        var walker = TreeWalker.ControlViewWalker;
        if (TryFindComposerByBottomProbe(target, walker, CheckTarget, elapsed) is { } probeResult)
            return probeResult;

        var root = AutomationElement.FromHandle(target.Window);
        bool isWorkBuddy = target.IntegrationId == "workbuddy";
        Condition inputType = BuildInputCondition(isWorkBuddy);
        var candidates = root.FindAll(TreeScope.Descendants, new AndCondition(
            inputType,
            new PropertyCondition(AutomationElement.IsEnabledProperty, true),
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false)));
        AppLogger.Info($"Application integration input controls: app={target.IntegrationId}, candidates={candidates.Count}, elapsedMs={elapsed.ElapsedMilliseconds}", "AppComposerFocus");

        var composer = SelectComposerFromCollection(
            target,
            candidates,
            walker,
            MaximumElements,
            isWorkBuddy,
            () => IsForeground(target),
            logCandidates: true,
            out int matchingControls,
            out bool ambiguous);

        if (composer != null)
        {
            StoreCachedComposer(target, composer);
        }

        if (CheckTarget() is { } afterScan)
        {
            AppLogger.Info(
                $"Application integration cached after timeout: app={target.IntegrationId}, cached={composer != null}, elapsedMs={elapsed.ElapsedMilliseconds}",
                "AppComposerFocus");
            return afterScan;
        }

        if (composer == null)
        {
            AppLogger.Info($"Application integration search: app={target.IntegrationId}, candidates={candidates.Count}, matching={matchingControls}, ambiguous={ambiguous}", "AppComposerFocus");
            return AppFocusResult.ComposerUnavailable;
        }

        return FocusResolvedComposer(target, composer, CheckTarget);
    }

    private static Condition BuildInputCondition(bool isWorkBuddy)
    {
        var editType = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit);
        return isWorkBuddy ? editType : new OrCondition(
            editType,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ComboBox),
            new AndCondition(
                new OrCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Custom),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document)),
                new PropertyCondition(AutomationElement.IsValuePatternAvailableProperty, true)));
    }

    private AppFocusResult FocusResolvedComposer(
        AppFocusTarget target,
        AutomationElement composer,
        Func<AppFocusResult?> checkTarget)
    {
        StoreCachedComposer(target, composer);
        if (checkTarget() is { } beforeFocus) return beforeFocus;
        if (HasEditableFocus(out _)) return AppFocusResult.ExistingInput;
        if (checkTarget() is { } afterFocusCheck) return afterFocusCheck;

        composer.SetFocus();
        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (checkTarget() is { } afterFocus) return afterFocus;
            if (composer.Current.HasKeyboardFocus || FocusIsWithin(composer))
                return AppFocusResult.ComposerFocused;
            if (attempt < 3) Thread.Sleep(15);
        }
        AppLogger.Info($"Application integration focus unconfirmed: app={target.IntegrationId}", "AppComposerFocus");
        return AppFocusResult.ComposerUnavailable;
    }

    private AppFocusResult? TryFindComposerByBottomProbe(
        AppFocusTarget target,
        TreeWalker walker,
        Func<AppFocusResult?> checkTarget,
        Stopwatch elapsed)
    {
        if (!GetWindowRect(target.Window, out var rect))
            return null;

        int windowHeight = rect.Bottom - rect.Top;
        var probes = BuildBottomComposerProbePoints(
            rect.Left, rect.Top, rect.Right, rect.Bottom, GetDpiScale(target.Window));
        if (probes.Count == 0)
            return null;

        bool isWorkBuddy = target.IntegrationId == "workbuddy";
        Condition subtreeCondition = new AndCondition(
            BuildInputCondition(isWorkBuddy),
            new PropertyCondition(AutomationElement.IsEnabledProperty, true),
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false));

        for (int index = 0; index < probes.Count; index++)
        {
            if (checkTarget() is { } duringProbe) return duringProbe;

            var (x, y) = probes[index];
            nint hwndAtPoint = WindowFromPoint(new POINT { X = x, Y = y });
            if (hwndAtPoint == 0 || GetAncestor(hwndAtPoint, GaRoot) != target.Window)
                continue;

            AutomationElement? hit;
            try
            {
                hit = AutomationElement.FromPoint(new System.Windows.Point(x, y));
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or COMException or
                InvalidOperationException or UnauthorizedAccessException or ArgumentException)
            {
                continue;
            }

            if (hit == null) continue;

            try
            {
                if (hit.Current.ProcessId != target.ProcessId)
                    continue;

                AutomationElement? current = hit;
                for (int depth = 0; current != null && depth <= 3; depth++)
                {
                    var item = current.Current;
                    var type = item.ControlType;
                    if (type == ControlType.Window || type == ControlType.Document)
                        break;

                    if (item.IsEnabled && !item.IsOffscreen && !item.IsPassword &&
                        !IsExcluded(Normalize(item.AutomationId)) && !IsExcluded(Normalize(item.Name)))
                    {
                        bool isCandidateInput = isWorkBuddy
                            ? type == ControlType.Edit && IsEditable(current, type)
                            : IsPotentialInput(type) && IsEditable(current, type);

                        if (isCandidateInput &&
                            (isWorkBuddy || ComposerScore(target.IntegrationId, item.AutomationId, item.Name) > 0))
                        {
                            AppLogger.Info($"Application integration bottom probe hit: app={target.IntegrationId}, probe={index}, depth={depth}, elapsedMs={elapsed.ElapsedMilliseconds}", "AppComposerFocus");
                            return FocusResolvedComposer(target, current, checkTarget);
                        }
                    }

                    var bounds = item.BoundingRectangle;
                    if (type != ControlType.Text && type != ControlType.Button && type != ControlType.Image &&
                        !bounds.IsEmpty && bounds.Height > 0 && bounds.Height <= windowHeight * 0.45)
                    {
                        var subtreeCandidates = current.FindAll(TreeScope.Descendants, subtreeCondition);
                        var found = SelectComposerFromCollection(
                            target,
                            subtreeCandidates,
                            walker,
                            12,
                            isWorkBuddy,
                            () => IsForeground(target),
                            logCandidates: false,
                            out _,
                            out _);
                        if (found != null)
                        {
                            AppLogger.Info($"Application integration bottom probe hit: app={target.IntegrationId}, probe={index}, subtreeDepth={depth}, elapsedMs={elapsed.ElapsedMilliseconds}", "AppComposerFocus");
                            return FocusResolvedComposer(target, found, checkTarget);
                        }
                    }

                    current = walker.GetParent(current);
                }
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or COMException or
                InvalidOperationException or UnauthorizedAccessException or ArgumentException)
            {
                // Ignore transient element errors during probe walk.
            }
        }

        AppLogger.Info($"Application integration bottom probe miss: app={target.IntegrationId}, probes={probes.Count}, elapsedMs={elapsed.ElapsedMilliseconds}", "AppComposerFocus");
        return null;
    }

    private static AutomationElement? SelectComposerFromCollection(
        AppFocusTarget target,
        AutomationElementCollection candidates,
        TreeWalker walker,
        int maxCount,
        bool isWorkBuddy,
        Func<bool> checkForeground,
        bool logCandidates,
        out int matchingControls,
        out bool ambiguous)
    {
        matchingControls = 0;
        ambiguous = false;

        if (isWorkBuddy)
        {
            var workBuddyEdits = new List<(AutomationElement Element, WorkBuddyEditCandidate Info)>();
            for (int index = 0; index < candidates.Count && index < maxCount; index++)
            {
                if (!checkForeground()) break;
                var element = candidates[index];
                var item = element.Current;
                if (!item.IsEnabled || item.IsOffscreen || item.IsPassword) continue;
                var type = item.ControlType;
                if (type != ControlType.Edit || !IsEditable(element, type)) continue;
                if (IsExcluded(Normalize(item.AutomationId)) || IsExcluded(Normalize(item.Name))) continue;

                int explicitScore = ComposerScore(target.IntegrationId, item.AutomationId, item.Name);
                bool hasButton = explicitScore == 0 && checkForeground() && HasWorkBuddyComposerControls(element, walker);
                double bottom = item.BoundingRectangle.IsEmpty ? double.NaN : item.BoundingRectangle.Bottom;
                workBuddyEdits.Add((element, new WorkBuddyEditCandidate(workBuddyEdits.Count, explicitScore > 0, hasButton, bottom)));
                matchingControls++;
                if (logCandidates && matchingControls <= 4)
                {
                    AppLogger.Info(
                        $"Application integration candidate: app={target.IntegrationId}, type={type.ProgrammaticName}, focusable={item.IsKeyboardFocusable}, explicit={explicitScore > 0}, hasBtn={hasButton}",
                        "AppComposerFocus");
                }
            }

            int winnerIndex = SelectWorkBuddyCandidateIndex(workBuddyEdits.Select(entry => entry.Info).ToList());
            return winnerIndex >= 0 ? workBuddyEdits[winnerIndex].Element : null;
        }

        AutomationElement? composer = null;
        int bestScore = 0;
        for (int index = 0; index < candidates.Count && index < maxCount; index++)
        {
            if (!checkForeground()) break;
            var element = candidates[index];
            var item = element.Current;
            if (!item.IsEnabled || item.IsOffscreen || item.IsPassword) continue;
            var type = item.ControlType;
            if (type != ControlType.Edit && type != ControlType.ComboBox && !IsEditable(element, type))
                continue;

            int score = ComposerScore(target.IntegrationId, item.AutomationId, item.Name);
            if (score == 0) continue;

            matchingControls++;
            if (logCandidates && matchingControls <= 4)
            {
                AppLogger.Info($"Application integration candidate: app={target.IntegrationId}, type={type.ProgrammaticName}, focusable={item.IsKeyboardFocusable}, score={score}", "AppComposerFocus");
            }
            if (!IsEditable(element, type)) continue;
            if (score > bestScore)
            {
                bestScore = score;
                composer = element;
                ambiguous = false;
            }
            else if (score == bestScore)
            {
                ambiguous = true;
            }
        }

        return ambiguous ? null : composer;
    }

    internal static int SelectWorkBuddyCandidateIndex(IReadOnlyList<WorkBuddyEditCandidate> candidates)
    {
        if (candidates.Count == 0) return -1;

        int bestIndex = 0;
        var best = candidates[0];
        for (int i = 1; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            if (IsBetterWorkBuddyCandidate(candidate, best))
            {
                best = candidate;
                bestIndex = i;
            }
        }
        return bestIndex;
    }

    private static bool IsBetterWorkBuddyCandidate(WorkBuddyEditCandidate candidate, WorkBuddyEditCandidate current)
    {
        if (candidate.HasExplicitScore != current.HasExplicitScore)
            return candidate.HasExplicitScore;
        if (candidate.HasComposerButton != current.HasComposerButton)
            return candidate.HasComposerButton;

        double candidateBottom = double.IsNaN(candidate.Bottom) ? double.MinValue : candidate.Bottom;
        double currentBottom = double.IsNaN(current.Bottom) ? double.MinValue : current.Bottom;
        if (!candidateBottom.Equals(currentBottom))
            return candidateBottom > currentBottom;

        return candidate.Index > current.Index;
    }

    internal static IReadOnlyList<(int X, int Y)> BuildBottomComposerProbePoints(
        int left, int top, int right, int bottom, double dpiScale)
    {
        int width = right - left;
        int height = bottom - top;
        if (width < 200 || height < 150)
            return Array.Empty<(int X, int Y)>();

        double scale = double.IsFinite(dpiScale) ? Math.Clamp(dpiScale, 0.5, 4.0) : 1.0;
        double minY = top + height * 0.45;
        double maxY = bottom - 12;

        ReadOnlySpan<double> xFractions = [0.55, 0.35, 0.78];
        ReadOnlySpan<int> bottomOffsetsDip = [85, 135, 50];

        var points = new List<(int X, int Y)>(xFractions.Length * bottomOffsetsDip.Length);
        foreach (int offsetDip in bottomOffsetsDip)
        {
            int y = (int)Math.Round(bottom - offsetDip * scale);
            if (y < minY || y > maxY) continue;

            foreach (double frac in xFractions)
            {
                int x = (int)Math.Round(left + width * frac);
                if (x > left + 10 && x < right - 10)
                {
                    points.Add((x, y));
                }
            }
        }

        return points;
    }

    private AppFocusResult? TryFocusCachedComposer(
        AppFocusTarget target,
        Func<AppFocusResult?> checkTarget,
        Stopwatch elapsed)
    {
        if (!TryGetCachedComposer(target, out var cached) || cached == null)
            return null;

        try
        {
            var cur = cached.Current;
            if (cur.ProcessId != target.ProcessId || !cur.IsEnabled || cur.IsOffscreen ||
                cur.IsPassword || !IsEditable(cached, cur.ControlType))
            {
                EvictCachedComposer(target);
                return null;
            }

            if (checkTarget() is { } beforeFocus) return beforeFocus;

            cached.SetFocus();
            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (checkTarget() is { } afterFocus) return afterFocus;
                if (cached.Current.HasKeyboardFocus || FocusIsWithin(cached))
                {
                    AppLogger.Info($"Application integration cache hit: app={target.IntegrationId}, elapsedMs={elapsed.ElapsedMilliseconds}", "AppComposerFocus");
                    return AppFocusResult.ComposerFocused;
                }
                if (attempt < 3) Thread.Sleep(15);
            }
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException or
            InvalidOperationException or UnauthorizedAccessException or ArgumentException)
        {
            // Stale element; evict and fall through to full scan.
        }

        EvictCachedComposer(target);
        return null;
    }

    private bool TryGetCachedComposer(AppFocusTarget target, out AutomationElement? element)
    {
        lock (_cacheLock)
        {
            if (_composerCache.TryGetValue((target.Window, target.ProcessId), out var entry) &&
                string.Equals(entry.IntegrationId, target.IntegrationId, StringComparison.Ordinal))
            {
                element = entry.Element;
                return true;
            }
            element = null;
            return false;
        }
    }

    private void StoreCachedComposer(AppFocusTarget target, AutomationElement element)
    {
        lock (_cacheLock)
        {
            if (_composerCache.Count >= MaxCachedWindows)
            {
                _composerCache.Clear();
            }
            _composerCache[(target.Window, target.ProcessId)] = (element, target.IntegrationId);
        }
    }

    private void EvictCachedComposer(AppFocusTarget target)
    {
        lock (_cacheLock)
        {
            _composerCache.Remove((target.Window, target.ProcessId));
        }
    }

    private void CacheExistingFocusIfComposer(AppFocusTarget target, AutomationElement? focusedElement)
    {
        if (focusedElement == null) return;
        try
        {
            var item = focusedElement.Current;
            if (item.ProcessId != target.ProcessId || item.IsPassword) return;
            if (IsExcluded(Normalize(item.AutomationId)) || IsExcluded(Normalize(item.Name))) return;
            StoreCachedComposer(target, focusedElement);
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException or
            InvalidOperationException or UnauthorizedAccessException or ArgumentException)
        {
            // Best-effort cache warm; never fail ExistingInput.
        }
    }

    private static bool FocusIsWithin(AutomationElement composer)
    {
        var focus = AutomationElement.FocusedElement;
        for (int depth = 0; focus != null && depth < 8; depth++)
        {
            if (Automation.Compare(focus, composer)) return true;
            focus = TreeWalker.RawViewWalker.GetParent(focus);
        }
        return false;
    }

    private static bool HasEditableFocus(out AutomationElement? focusedElement)
    {
        var focused = AutomationElement.FocusedElement;
        if (focused != null)
        {
            var item = focused.Current;
            if (item.IsEnabled && IsPotentialInput(item.ControlType) && IsEditable(focused, item.ControlType))
            {
                focusedElement = focused;
                return true;
            }
        }
        focusedElement = null;
        return false;
    }

    private static bool IsPotentialInput(ControlType type) =>
        type == ControlType.Edit || type == ControlType.Document || type == ControlType.Custom ||
        type == ControlType.ComboBox;

    private static bool IsEditable(AutomationElement element, ControlType type) =>
        element.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) && pattern is ValuePattern value
            ? !value.Current.IsReadOnly
            : type == ControlType.Edit;

    internal static bool ShouldCheckWorkBuddyComposerControls(
        string integrationId,
        int currentScore,
        string automationId,
        string name) =>
        integrationId == "workbuddy" &&
        currentScore == 0 &&
        !IsExcluded(Normalize(automationId)) &&
        !IsExcluded(Normalize(name));

    internal static bool HasWorkBuddyComposerButton(IEnumerable<string> buttonNames)
    {
        foreach (string name in buttonNames)
        {
            string label = Normalize(name);
            if (label.StartsWith("语音输入", StringComparison.Ordinal) ||
                label.StartsWith("voiceinput", StringComparison.Ordinal) ||
                label is "发送" or "发送消息" or "send" or "sendmessage" or
                "停止" or "停止生成" or "stop" or "stopgenerating")
            {
                return true;
            }
        }
        return false;
    }

    internal static int ComposerScore(string id, string automationId, string name)
    {
        string key = Normalize(automationId);
        string label = Normalize(name);
        if (IsExcluded(key) || IsExcluded(label)) return 0;

        if (key is "composer" or "chatinput" or "chatinputfield" or "messageinput" or "prompteditor")
            return 2;
        if (id == "chatgpt" && key == "prompttextarea") return 2;

        bool common = label is "messageinput" or "chatinput" or "promptinput" or "输入消息" or "消息输入" or "对话输入框";
        bool specific = id switch
        {
            "wechat" => label is "编辑消息",
            "antigravity" => label is "askagent" or "messageagent" or "agentinput" or "向agent提问",
            "chatgpt" => label is "askanything" or "messagechatgpt" or "询问任何问题",
            "claude" => label is "replytoclaude" or "messageclaude" or "回复claude",
            "deepseek" => label is "messagedeepseek" or "给deepseek发送消息" ||
                label.StartsWith("描述你想要构建的内容", StringComparison.Ordinal),
            "workbuddy" => label is "messageworkbuddy" or "给workbuddy发送消息",
            _ => false
        };
        return common || specific ? 1 : 0;
    }

    private static bool HasWorkBuddyComposerControls(AutomationElement editor, TreeWalker walker)
    {
        var container = editor;
        for (int depth = 0; depth < 2; depth++)
        {
            container = walker.GetParent(container);
            if (container == null) return false;
            var containerType = container.Current.ControlType;
            if (containerType == ControlType.Window || containerType == ControlType.Document)
                return false;

            if (ContainsWorkBuddyComposerButton(container, TreeScope.Children) ||
                ContainsWorkBuddyComposerButton(container, TreeScope.Descendants))
            {
                return true;
            }
        }
        return false;
    }

    private static bool ContainsWorkBuddyComposerButton(AutomationElement container, TreeScope scope)
    {
        var cache = new CacheRequest { AutomationElementMode = AutomationElementMode.None };
        cache.Add(AutomationElement.NameProperty);
        using (cache.Activate())
        {
            var buttons = container.FindAll(scope,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
            var names = new List<string>(Math.Min(buttons.Count, 40));
            for (int i = 0; i < buttons.Count && i < 40; i++)
            {
                names.Add(buttons[i].Cached.Name);
            }
            return HasWorkBuddyComposerButton(names);
        }
    }

    private static string Normalize(string text) =>
        string.Concat(text.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    private static bool IsExcluded(string text) =>
        text.Contains("search", StringComparison.Ordinal) || text.Contains("password", StringComparison.Ordinal) ||
        text.Contains("terminal", StringComparison.Ordinal) || text.Contains("codeeditor", StringComparison.Ordinal) ||
        text.Contains("搜索", StringComparison.Ordinal) || text.Contains("密码", StringComparison.Ordinal) ||
        text.Contains("终端", StringComparison.Ordinal);

    private static double GetDpiScale(nint window)
    {
        try
        {
            uint dpi = GetDpiForWindow(window);
            return dpi > 0 ? dpi / 96.0 : 1.0;
        }
        catch
        {
            return 1.0;
        }
    }

    private const uint GaRoot = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(POINT point);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint hwnd, uint gaFlags);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);
}
