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

        var root = AutomationElement.FromHandle(target.Window);
        var walker = TreeWalker.ControlViewWalker;
        bool isWorkBuddy = target.IntegrationId == "workbuddy";
        var editType = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit);
        Condition inputType = isWorkBuddy ? editType : new OrCondition(
            editType,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ComboBox),
            new AndCondition(
                new OrCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Custom),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document)),
                new PropertyCondition(AutomationElement.IsValuePatternAvailableProperty, true)));

        var cache = new CacheRequest
        {
            TreeScope = TreeScope.Element,
            AutomationElementMode = AutomationElementMode.Full
        };
        cache.Add(AutomationElement.ControlTypeProperty);
        cache.Add(AutomationElement.IsEnabledProperty);
        cache.Add(AutomationElement.IsOffscreenProperty);
        cache.Add(AutomationElement.IsPasswordProperty);
        cache.Add(AutomationElement.IsKeyboardFocusableProperty);
        cache.Add(AutomationElement.AutomationIdProperty);
        cache.Add(AutomationElement.NameProperty);
        cache.Add(AutomationElement.IsValuePatternAvailableProperty);
        cache.Add(ValuePattern.Pattern);
        cache.Add(ValuePattern.IsReadOnlyProperty);

        AutomationElementCollection candidates;
        using (cache.Activate())
        {
            candidates = root.FindAll(TreeScope.Descendants, inputType);
        }

        AppLogger.Info($"Application integration input controls: app={target.IntegrationId}, candidates={candidates.Count}, elapsedMs={elapsed.ElapsedMilliseconds}", "AppComposerFocus");

        AutomationElement? composer = null;
        int bestScore = 0;
        bool ambiguous = false;
        int matchingControls = 0;
        int visibleControls = 0;
        for (int index = 0; index < candidates.Count && index < MaximumElements; index++)
        {
            if (cancellationToken.IsCancellationRequested || !isVoiceLive() || !IsForeground(target))
                break;

            var element = candidates[index];
            var item = element.Cached;
            if (!item.IsEnabled || item.IsOffscreen || item.IsPassword) continue;

            visibleControls++;
            var type = item.ControlType;
            bool editable = IsCachedEditable(element, type);
            if (type != ControlType.Edit && type != ControlType.ComboBox && !editable)
                continue;

            int score = ComposerScore(target.IntegrationId, item.AutomationId, item.Name);
            if (ShouldCheckWorkBuddyComposerControls(target.IntegrationId, score, item.AutomationId, item.Name) &&
                IsForeground(target) &&
                HasWorkBuddyComposerControls(element, walker))
            {
                score = 1;
            }
            if (score == 0) continue;

            matchingControls++;
            if (matchingControls <= 4)
            {
                AppLogger.Info(
                    $"Application integration candidate: app={target.IntegrationId}, type={type.ProgrammaticName}, focusable={item.IsKeyboardFocusable}, editable={editable}, hasId={!string.IsNullOrWhiteSpace(item.AutomationId)}, hasName={!string.IsNullOrWhiteSpace(item.Name)}, score={score}",
                    "AppComposerFocus");
            }
            if (!editable) continue;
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

        if (composer != null && !ambiguous)
        {
            StoreCachedComposer(target, composer);
        }

        if (CheckTarget() is { } afterScan)
        {
            AppLogger.Info(
                $"Application integration cached after timeout: app={target.IntegrationId}, cached={composer != null && !ambiguous}, visible={visibleControls}, elapsedMs={elapsed.ElapsedMilliseconds}",
                "AppComposerFocus");
            return afterScan;
        }

        if (composer == null || ambiguous)
        {
            AppLogger.Info($"Application integration search: app={target.IntegrationId}, candidates={candidates.Count}, visible={visibleControls}, matching={matchingControls}, ambiguous={ambiguous}", "AppComposerFocus");
            return AppFocusResult.ComposerUnavailable;
        }

        if (HasEditableFocus(out _)) return AppFocusResult.ExistingInput;
        if (CheckTarget() is { } afterFocusCheck) return afterFocusCheck;

        composer.SetFocus();
        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (CheckTarget() is { } afterFocus) return afterFocus;
            if (composer.Current.HasKeyboardFocus || FocusIsWithin(composer))
                return AppFocusResult.ComposerFocused;
            if (attempt < 3) Thread.Sleep(15);
        }
        AppLogger.Info($"Application integration focus unconfirmed: app={target.IntegrationId}", "AppComposerFocus");
        return AppFocusResult.ComposerUnavailable;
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
            int score = ComposerScore(target.IntegrationId, item.AutomationId, item.Name);
            if (score > 0 || (ShouldCheckWorkBuddyComposerControls(target.IntegrationId, score, item.AutomationId, item.Name) &&
                HasWorkBuddyComposerControls(focusedElement, TreeWalker.ControlViewWalker)))
            {
                StoreCachedComposer(target, focusedElement);
            }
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

    private static bool IsCachedEditable(AutomationElement element, ControlType type) =>
        element.TryGetCachedPattern(ValuePattern.Pattern, out var pattern) && pattern is ValuePattern value
            ? !value.Cached.IsReadOnly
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

    internal static bool HasWorkBuddyButtonPair(IEnumerable<string> buttonNames)
    {
        bool voiceInput = false;
        bool send = false;
        foreach (string name in buttonNames)
        {
            string label = Normalize(name);
            voiceInput |= label.StartsWith("语音输入", StringComparison.Ordinal) ||
                label.StartsWith("voiceinput", StringComparison.Ordinal);
            send |= label is "发送" or "发送消息" or "send" or "sendmessage";
            if (voiceInput && send) return true;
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

            if (ContainsWorkBuddyButtonPair(container, TreeScope.Children) ||
                ContainsWorkBuddyButtonPair(container, TreeScope.Descendants))
            {
                return true;
            }
        }
        return false;
    }

    private static bool ContainsWorkBuddyButtonPair(AutomationElement container, TreeScope scope)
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
            return HasWorkBuddyButtonPair(names);
        }
    }

    private static string Normalize(string text) =>
        string.Concat(text.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    private static bool IsExcluded(string text) =>
        text.Contains("search", StringComparison.Ordinal) || text.Contains("password", StringComparison.Ordinal) ||
        text.Contains("terminal", StringComparison.Ordinal) || text.Contains("codeeditor", StringComparison.Ordinal) ||
        text.Contains("搜索", StringComparison.Ordinal) || text.Contains("密码", StringComparison.Ordinal) ||
        text.Contains("终端", StringComparison.Ordinal);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
}
