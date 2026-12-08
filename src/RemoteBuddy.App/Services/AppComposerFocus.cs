// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Diagnostics;
using System.Runtime.InteropServices;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Platform.Windows.Input;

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
    private const uint UiaConnectionTimeoutMs = 200;
    // Aligned with FocusTimeout so a stalled UIA3 call never outlives WaitAsync(FocusTimeout)
    // or holds _findingComposer past the focus budget.
    private const uint UiaTransactionTimeoutMs = 350;
    private const int MaximumElements = 180;
    private const int MaxCachedWindows = 16;
    private int _findingComposer;
    private readonly object _cacheLock = new();
    private readonly Dictionary<(nint Window, uint ProcessId), (IUIAutomationElement Element, string IntegrationId)> _composerCache = new();
    private readonly Lazy<IUIAutomation> _uia = new(
        () => NativeUiAutomation.Create(connectionTimeoutMs: UiaConnectionTimeoutMs, transactionTimeoutMs: UiaTransactionTimeoutMs),
        LazyThreadSafetyMode.ExecutionAndPublication);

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
        // Electron-style installers keep WorkBuddy.exe as a launcher in the install
        // root; the window that actually takes foreground is versioned
        // versions\<version>\WorkBuddy-app.exe, whose process name is WorkBuddy-app.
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
            catch (Exception ex) when (ex is COMException or InvalidOperationException or
                UnauthorizedAccessException or ArgumentException)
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
        int Width,
        double Bottom);

    internal readonly record struct ChatGptEditCandidate(
        int Index,
        bool HasComposerButtons,
        int Width,
        int Bottom);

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

        var uia = _uia.Value;
        var candidateCacheRequest = CreateCandidateCacheRequest(uia);
        if (HasEditableFocus(uia, candidateCacheRequest, out var existingFocus))
        {
            CacheExistingFocusIfComposer(target, existingFocus);
            return AppFocusResult.ExistingInput;
        }

        if (TryFocusCachedComposer(uia, candidateCacheRequest, target, CheckTarget, elapsed) is { } cachedResult)
            return cachedResult;

        var controlWalker = uia.ControlViewWalker;
        var buttonNameCacheRequest = CreateButtonNameCacheRequest(uia);
        bool isWorkBuddy = target.IntegrationId == "workbuddy";
        var root = uia.ElementFromHandle(target.Window);
        var fullCondition = BuildEnabledOnscreenInputCondition(uia, isWorkBuddy);
        var candidates = root.FindAllBuildCache(UiaIds.TreeScopeDescendants, fullCondition, candidateCacheRequest);
        AppLogger.Info($"Application integration input controls: app={target.IntegrationId}, candidates={candidates.Length}, elapsedMs={elapsed.ElapsedMilliseconds}", "AppComposerFocus");

        double maxContainerHeight = GetMaxComposerContainerHeight(target.Window);
        var composer = SelectComposerFromCollection(
            uia,
            controlWalker,
            buttonNameCacheRequest,
            target,
            candidates,
            MaximumElements,
            isWorkBuddy,
            maxContainerHeight,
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
            AppLogger.Info($"Application integration search: app={target.IntegrationId}, candidates={candidates.Length}, matching={matchingControls}, ambiguous={ambiguous}", "AppComposerFocus");
            return AppFocusResult.ComposerUnavailable;
        }

        return FocusResolvedComposer(uia, candidateCacheRequest, target, composer, CheckTarget, elapsed);
    }

    private static IUIAutomationCacheRequest CreateCandidateCacheRequest(IUIAutomation uia)
    {
        var cache = uia.CreateCacheRequest();
        cache.TreeScope = UiaIds.TreeScopeElement;
        cache.AutomationElementMode = UiaIds.AutomationElementModeFull;
        cache.AddProperty(UiaIds.PropertyProcessId);
        cache.AddProperty(UiaIds.PropertyControlType);
        cache.AddProperty(UiaIds.PropertyIsEnabled);
        cache.AddProperty(UiaIds.PropertyIsOffscreen);
        cache.AddProperty(UiaIds.PropertyIsPassword);
        cache.AddProperty(UiaIds.PropertyIsKeyboardFocusable);
        cache.AddProperty(UiaIds.PropertyHasKeyboardFocus);
        cache.AddProperty(UiaIds.PropertyAutomationId);
        cache.AddProperty(UiaIds.PropertyName);
        cache.AddProperty(UiaIds.PropertyBoundingRectangle);
        cache.AddProperty(UiaIds.PropertyIsValuePatternAvailable);
        cache.AddProperty(UiaIds.PropertyValueIsReadOnly);
        cache.AddPattern(UiaIds.PatternValue);
        return cache;
    }

    private static IUIAutomationCacheRequest CreateButtonNameCacheRequest(IUIAutomation uia)
    {
        var cache = uia.CreateCacheRequest();
        cache.TreeScope = UiaIds.TreeScopeElement;
        cache.AutomationElementMode = UiaIds.AutomationElementModeNone;
        cache.AddProperty(UiaIds.PropertyName);
        return cache;
    }

    private static IUIAutomationCondition BuildEnabledOnscreenInputCondition(IUIAutomation uia, bool isWorkBuddy)
    {
        var inputCondition = BuildInputCondition(uia, isWorkBuddy);
        var enabledCondition = uia.CreatePropertyCondition(UiaIds.PropertyIsEnabled, true);
        var onscreenCondition = uia.CreatePropertyCondition(UiaIds.PropertyIsOffscreen, false);
        return uia.CreateAndConditionFromArray([inputCondition, enabledCondition, onscreenCondition]);
    }

    private static IUIAutomationCondition BuildInputCondition(IUIAutomation uia, bool isWorkBuddy)
    {
        var editType = uia.CreatePropertyCondition(UiaIds.PropertyControlType, UiaIds.ControlTypeEdit);
        if (isWorkBuddy)
            return editType;

        var comboType = uia.CreatePropertyCondition(UiaIds.PropertyControlType, UiaIds.ControlTypeComboBox);
        var customOrDoc = uia.CreateOrCondition(
            uia.CreatePropertyCondition(UiaIds.PropertyControlType, UiaIds.ControlTypeCustom),
            uia.CreatePropertyCondition(UiaIds.PropertyControlType, UiaIds.ControlTypeDocument));
        var valueAvailable = uia.CreatePropertyCondition(UiaIds.PropertyIsValuePatternAvailable, true);
        var valueInput = uia.CreateAndCondition(customOrDoc, valueAvailable);
        return uia.CreateOrConditionFromArray([editType, comboType, valueInput]);
    }

    private AppFocusResult FocusResolvedComposer(
        IUIAutomation uia,
        IUIAutomationCacheRequest candidateCacheRequest,
        AppFocusTarget target,
        IUIAutomationElement composer,
        Func<AppFocusResult?> checkTarget,
        Stopwatch elapsed)
    {
        StoreCachedComposer(target, composer);
        var result = TryFocusElement(uia, candidateCacheRequest, target, composer, checkTarget, out string focusMethod);
        if (result == AppFocusResult.ComposerFocused)
        {
            AppLogger.Info($"Application integration focused: app={target.IntegrationId}, method={focusMethod}, elapsedMs={elapsed.ElapsedMilliseconds}", "AppComposerFocus");
        }
        else if (result == AppFocusResult.ComposerUnavailable)
        {
            AppLogger.Info($"Application integration focus unconfirmed: app={target.IntegrationId}, elapsedMs={elapsed.ElapsedMilliseconds}", "AppComposerFocus");
        }
        return result;
    }

    private static IUIAutomationElement? SelectComposerFromCollection(
        IUIAutomation uia,
        IUIAutomationTreeWalker walker,
        IUIAutomationCacheRequest buttonNameCacheRequest,
        AppFocusTarget target,
        IUIAutomationElementArray candidates,
        int maxCount,
        bool isWorkBuddy,
        double maxContainerHeight,
        Func<bool> checkForeground,
        bool logCandidates,
        out int matchingControls,
        out bool ambiguous)
    {
        matchingControls = 0;
        ambiguous = false;
        int total = candidates.Length;

        if (isWorkBuddy)
        {
            var validEdits = new List<(IUIAutomationElement Element, int ExplicitScore, int Width, double Bottom)>();
            for (int index = 0; index < total && index < maxCount; index++)
            {
                if (!checkForeground()) break;
                var element = candidates.GetElement(index);
                if (element.CachedIsEnabled == 0 || element.CachedIsOffscreen != 0 || element.CachedIsPassword != 0)
                    continue;
                int type = element.CachedControlType;
                if (type != UiaIds.ControlTypeEdit || !IsEditableCached(element, type))
                    continue;

                string automationId = element.CachedAutomationId ?? string.Empty;
                string name = element.CachedName ?? string.Empty;
                if (IsExcluded(Normalize(automationId)) || IsExcluded(Normalize(name)))
                    continue;

                int explicitScore = ComposerScore(target.IntegrationId, automationId, name);
                var bounds = element.CachedBoundingRectangle;
                double bottom = bounds.IsEmpty ? double.NaN : bounds.Bottom;
                validEdits.Add((element, explicitScore, bounds.Width, bottom));
                matchingControls++;
                if (logCandidates && matchingControls <= 4)
                {
                    AppLogger.Info(
                        $"Application integration candidate: app={target.IntegrationId}, type=ControlType.Edit, focusable={element.CachedIsKeyboardFocusable != 0}, explicit={explicitScore > 0}",
                        "AppComposerFocus");
                }
            }

            if (validEdits.Count == 0) return null;
            TryGetWindowVerticalBounds(target.Window, out int wbTop, out int wbHeight);
            if (validEdits.Count == 1)
            {
                var single = validEdits[0];
                if (single.ExplicitScore > 0 ||
                    IsLowerHalfWideBounds(single.Width, single.Bottom, wbTop, wbHeight) ||
                    (checkForeground() && HasWorkBuddyComposerControls(uia, single.Element, walker, buttonNameCacheRequest, maxContainerHeight)))
                {
                    return single.Element;
                }
                return null;
            }

            var scored = new List<WorkBuddyEditCandidate>(validEdits.Count);
            for (int i = 0; i < validEdits.Count; i++)
            {
                var entry = validEdits[i];
                bool hasButton = entry.ExplicitScore == 0 && checkForeground() &&
                    HasWorkBuddyComposerControls(uia, entry.Element, walker, buttonNameCacheRequest, maxContainerHeight);
                scored.Add(new WorkBuddyEditCandidate(i, entry.ExplicitScore > 0, hasButton, entry.Width, entry.Bottom));
            }

            int winnerIndex = SelectWorkBuddyCandidateIndex(scored, wbTop, wbHeight);
            return winnerIndex >= 0 ? validEdits[winnerIndex].Element : null;
        }

        bool supportsLocaleAgnosticFallback = target.IntegrationId is "chatgpt" or "antigravity";
        IUIAutomationElement? composer = null;
        int bestScore = 0;
        List<(IUIAutomationElement Element, ChatGptEditCandidate Candidate)>? fallbackCandidates =
            supportsLocaleAgnosticFallback ? [] : null;
        for (int index = 0; index < total && index < maxCount; index++)
        {
            if (!checkForeground()) break;
            var element = candidates.GetElement(index);
            if (element.CachedIsEnabled == 0 || element.CachedIsOffscreen != 0 || element.CachedIsPassword != 0)
                continue;
            int type = element.CachedControlType;
            if (type != UiaIds.ControlTypeEdit && type != UiaIds.ControlTypeComboBox && !IsEditableCached(element, type))
                continue;

            string automationId = element.CachedAutomationId ?? string.Empty;
            string name = element.CachedName ?? string.Empty;
            bool excluded = IsExcluded(Normalize(automationId)) || IsExcluded(Normalize(name));
            int score = ComposerScore(target.IntegrationId, automationId, name);
            bool hasChatGptButtons = false;
            if (score == 0 &&
                target.IntegrationId == "chatgpt" &&
                type == UiaIds.ControlTypeEdit &&
                !excluded)
            {
                hasChatGptButtons = HasChatGptComposerControls(uia, element, walker, buttonNameCacheRequest, maxContainerHeight);
                if (hasChatGptButtons)
                    score = 1;
            }
            if (fallbackCandidates != null &&
                !excluded &&
                IsEditableCached(element, type) &&
                (target.IntegrationId == "chatgpt"
                    ? type == UiaIds.ControlTypeEdit
                    : type == UiaIds.ControlTypeComboBox || type == UiaIds.ControlTypeEdit))
            {
                var bounds = element.CachedBoundingRectangle;
                fallbackCandidates.Add((element, new ChatGptEditCandidate(fallbackCandidates.Count, hasChatGptButtons, bounds.Width, bounds.Bottom)));
            }
            if (score == 0) continue;

            matchingControls++;
            if (logCandidates && matchingControls <= 4)
            {
                AppLogger.Info($"Application integration candidate: app={target.IntegrationId}, type={ControlTypeLogName(type)}, focusable={element.CachedIsKeyboardFocusable != 0}, score={score}", "AppComposerFocus");
            }
            if (!IsEditableCached(element, type)) continue;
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

        if (composer == null && !ambiguous && fallbackCandidates is { Count: > 0 })
        {
            TryGetWindowVerticalBounds(target.Window, out int windowTop, out int windowHeight);
            int fallbackIndex = SelectChatGptFallbackEditIndex(
                fallbackCandidates.Select(entry => entry.Candidate).ToList(),
                windowTop,
                windowHeight);
            if (fallbackIndex >= 0)
            {
                composer = fallbackCandidates[fallbackIndex].Element;
                matchingControls++;
            }
        }

        return ambiguous ? null : composer;
    }

    private const int MinimumComposerWidth = 180;

    private static void TryGetWindowVerticalBounds(nint window, out int windowTop, out int windowHeight)
    {
        if (GetWindowRect(window, out var rect))
        {
            windowTop = rect.Top;
            windowHeight = rect.Bottom - rect.Top;
            return;
        }
        windowTop = 0;
        windowHeight = 0;
    }

    private static bool IsLowerHalfWideBounds(int width, double bottom, int windowTop, int windowHeight) =>
        windowHeight > 0 &&
        width >= MinimumComposerWidth &&
        !double.IsNaN(bottom) &&
        bottom > windowTop + windowHeight * 0.45;

    internal static int SelectChatGptFallbackEditIndex(
        IReadOnlyList<ChatGptEditCandidate> candidates,
        int windowTop,
        int windowHeight)
    {
        int bestIndex = -1;
        ChatGptEditCandidate best = default;
        for (int i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            if (!IsLowerHalfWideBounds(candidate.Width, candidate.Bottom, windowTop, windowHeight))
                continue;

            if (bestIndex < 0 ||
                (candidate.HasComposerButtons != best.HasComposerButtons
                    ? candidate.HasComposerButtons
                    : candidate.Bottom != best.Bottom
                        ? candidate.Bottom > best.Bottom
                        : candidate.Index > best.Index))
            {
                best = candidate;
                bestIndex = i;
            }
        }
        return bestIndex;
    }

    private static string ControlTypeLogName(int controlType) => controlType switch
    {
        UiaIds.ControlTypeEdit => "ControlType.Edit",
        UiaIds.ControlTypeComboBox => "ControlType.ComboBox",
        UiaIds.ControlTypeDocument => "ControlType.Document",
        UiaIds.ControlTypeCustom => "ControlType.Custom",
        _ => $"ControlType({controlType})"
    };

    internal static int SelectWorkBuddyCandidateIndex(
        IReadOnlyList<WorkBuddyEditCandidate> candidates,
        int windowTop,
        int windowHeight)
    {
        if (candidates.Count == 0) return -1;

        int bestIndex = -1;
        WorkBuddyEditCandidate best = default;
        for (int i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            bool eligible = candidate.HasExplicitScore ||
                candidate.HasComposerButton ||
                IsLowerHalfWideBounds(candidate.Width, candidate.Bottom, windowTop, windowHeight);
            if (!eligible) continue;

            if (bestIndex < 0 || IsBetterWorkBuddyCandidate(candidate, best))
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

    private AppFocusResult? TryFocusCachedComposer(
        IUIAutomation uia,
        IUIAutomationCacheRequest candidateCacheRequest,
        AppFocusTarget target,
        Func<AppFocusResult?> checkTarget,
        Stopwatch elapsed)
    {
        if (!TryGetCachedComposer(target, out var cached) || cached == null)
            return null;

        try
        {
            var updated = cached.BuildUpdatedCache(candidateCacheRequest);
            bool enabled = updated.CachedIsEnabled != 0;
            bool offscreen = updated.CachedIsOffscreen != 0;
            if (!enabled || offscreen)
            {
                AppLogger.Info(
                    $"Application integration cache evict: app={target.IntegrationId}, reason=validation, enabled={enabled}, offscreen={offscreen}, elapsedMs={elapsed.ElapsedMilliseconds}",
                    "AppComposerFocus");
                EvictCachedComposer(target);
                return null;
            }

            if (checkTarget() is { } beforeFocus)
            {
                AppLogger.Info(
                    $"Application integration cache stopped: app={target.IntegrationId}, stage=validate, result={beforeFocus}, elapsedMs={elapsed.ElapsedMilliseconds}",
                    "AppComposerFocus");
                return beforeFocus;
            }

            var focusResult = TryFocusElement(uia, candidateCacheRequest, target, updated, checkTarget, out string focusMethod);
            if (focusResult is AppFocusResult.ComposerFocused or AppFocusResult.ExistingInput)
            {
                AppLogger.Info(
                    $"Application integration cache hit: app={target.IntegrationId}, method={focusMethod}, result={focusResult}, elapsedMs={elapsed.ElapsedMilliseconds}",
                    "AppComposerFocus");
                return focusResult;
            }

            if (focusResult is AppFocusResult.TimedOut or AppFocusResult.ForegroundChanged)
            {
                AppLogger.Info(
                    $"Application integration cache stopped: app={target.IntegrationId}, stage=focus, result={focusResult}, elapsedMs={elapsed.ElapsedMilliseconds}",
                    "AppComposerFocus");
                return focusResult;
            }

            AppLogger.Info(
                $"Application integration cache evict: app={target.IntegrationId}, reason=unconfirmed, elapsedMs={elapsed.ElapsedMilliseconds}",
                "AppComposerFocus");
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or
            UnauthorizedAccessException or ArgumentException)
        {
            AppLogger.Info(
                $"Application integration cache evict: app={target.IntegrationId}, reason=exception, exType={ex.GetType().Name}, code=0x{ex.HResult:X8}, elapsedMs={elapsed.ElapsedMilliseconds}",
                "AppComposerFocus");
        }

        EvictCachedComposer(target);
        return null;
    }

    private static AppFocusResult TryFocusElement(
        IUIAutomation uia,
        IUIAutomationCacheRequest candidateCacheRequest,
        AppFocusTarget target,
        IUIAutomationElement composer,
        Func<AppFocusResult?> checkTarget,
        out string focusMethod)
    {
        focusMethod = "none";
        if (checkTarget() is { } beforeFocus) return beforeFocus;
        if (HasEditableFocus(uia, candidateCacheRequest, out _))
        {
            focusMethod = "existingInput";
            return AppFocusResult.ExistingInput;
        }

        int? controlType = null;
        try
        {
            controlType = composer.CachedControlType;
            composer.SetFocus();
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (checkTarget() is { } afterFocus) return afterFocus;
                if (composer.CurrentHasKeyboardFocus != 0 || FocusIsWithin(uia, composer))
                {
                    focusMethod = "setFocus";
                    return AppFocusResult.ComposerFocused;
                }
                if (attempt < 2) Thread.Sleep(15);
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or
            UnauthorizedAccessException or ArgumentException)
        {
            if (controlType == null)
            {
                return AppFocusResult.ComposerUnavailable;
            }
        }

        if (checkTarget() is { } beforeClick) return beforeClick;
        if (controlType != UiaIds.ControlTypeEdit)
            return AppFocusResult.ComposerUnavailable;

        if (!TryGetClickPointInWindow(composer, target.Window, out int clickX, out int clickY))
            return AppFocusResult.ComposerUnavailable;

        if (checkTarget() is { } beforeSendClick) return beforeSendClick;
        if (HasEditableFocus(uia, candidateCacheRequest, out _))
        {
            focusMethod = "existingInput";
            return AppFocusResult.ExistingInput;
        }

        if (!SendSyntheticLeftClickPreservingCursor(clickX, clickY))
            return AppFocusResult.ComposerUnavailable;

        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (checkTarget() is { } afterClick) return afterClick;
            if (composer.CurrentHasKeyboardFocus != 0 || FocusIsWithin(uia, composer) ||
                HasEditableFocus(uia, candidateCacheRequest, out _))
            {
                focusMethod = "clickFallback";
                return AppFocusResult.ComposerFocused;
            }
            if (attempt < 3) Thread.Sleep(15);
        }

        return AppFocusResult.ComposerUnavailable;
    }

    private static bool TryGetClickPointInWindow(IUIAutomationElement composer, nint targetWindow, out int x, out int y)
    {
        try
        {
            composer.GetClickablePoint(out var clickable, out int gotClickable);
            if (gotClickable != 0 && IsPointInTargetWindow(clickable.X, clickable.Y, targetWindow))
            {
                x = clickable.X;
                y = clickable.Y;
                return true;
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException)
        {
            // Fall back to bounding rectangle center below.
        }

        try
        {
            var rect = composer.CachedBoundingRectangle;
            if (TryComputeClickPoint(rect.Left, rect.Top, rect.Width, rect.Height, out x, out y) &&
                IsPointInTargetWindow(x, y, targetWindow))
            {
                return true;
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException)
        {
            // Fall through.
        }

        x = 0;
        y = 0;
        return false;
    }

    private static bool IsPointInTargetWindow(int x, int y, nint targetWindow)
    {
        nint hwndAtPoint = WindowFromPoint(new POINT { X = x, Y = y });
        return hwndAtPoint != 0 && GetAncestor(hwndAtPoint, GaRoot) == targetWindow;
    }

    internal static bool TryComputeClickPoint(double left, double top, double width, double height, out int x, out int y)
    {
        if (!double.IsFinite(left) || !double.IsFinite(top) ||
            !double.IsFinite(width) || !double.IsFinite(height) ||
            width < 4 || height < 4)
        {
            x = 0;
            y = 0;
            return false;
        }

        x = (int)Math.Round(left + width / 2.0);
        y = (int)Math.Round(top + height / 2.0);
        return true;
    }

    private static bool SendSyntheticLeftClickPreservingCursor(int x, int y)
    {
        bool hasSavedCursor = GetCursorPos(out var savedCursor);
        try
        {
            if (!SetCursorPos(x, y)) return false;

            var inputs = new[]
            {
                new INPUT
                {
                    type = NativeInputSender.INPUT_MOUSE,
                    u = new InputUnion
                    {
                        mi = new MOUSEINPUT
                        {
                            dwFlags = MouseEventFLeftDown,
                            dwExtraInfo = NativeInputSender.SyntheticEventMarker
                        }
                    }
                },
                new INPUT
                {
                    type = NativeInputSender.INPUT_MOUSE,
                    u = new InputUnion
                    {
                        mi = new MOUSEINPUT
                        {
                            dwFlags = MouseEventFLeftUp,
                            dwExtraInfo = NativeInputSender.SyntheticEventMarker
                        }
                    }
                }
            };
            return NativeInputSender.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) == inputs.Length;
        }
        finally
        {
            if (hasSavedCursor)
            {
                SetCursorPos(savedCursor.X, savedCursor.Y);
            }
        }
    }

    private bool TryGetCachedComposer(AppFocusTarget target, out IUIAutomationElement? element)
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

    private void StoreCachedComposer(AppFocusTarget target, IUIAutomationElement element)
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

    private void CacheExistingFocusIfComposer(AppFocusTarget target, IUIAutomationElement? focusedElement)
    {
        if (focusedElement == null) return;
        try
        {
            if ((uint)focusedElement.CachedProcessId != target.ProcessId || focusedElement.CachedIsPassword != 0)
                return;
            string automationId = focusedElement.CachedAutomationId ?? string.Empty;
            string name = focusedElement.CachedName ?? string.Empty;
            if (IsExcluded(Normalize(automationId)) || IsExcluded(Normalize(name)))
                return;
            StoreCachedComposer(target, focusedElement);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or
            UnauthorizedAccessException or ArgumentException)
        {
            // Best-effort cache warm; never fail ExistingInput.
        }
    }

    private static bool FocusIsWithin(IUIAutomation uia, IUIAutomationElement composer)
    {
        var focus = uia.GetFocusedElement();
        var walker = uia.RawViewWalker;
        for (int depth = 0; focus != null && depth < 8; depth++)
        {
            if (uia.CompareElements(focus, composer) != 0) return true;
            focus = walker.GetParentElement(focus);
        }
        return false;
    }

    private static bool HasEditableFocus(
        IUIAutomation uia,
        IUIAutomationCacheRequest candidateCacheRequest,
        out IUIAutomationElement? focusedElement)
    {
        var focused = uia.GetFocusedElementBuildCache(candidateCacheRequest);
        if (focused != null && focused.CachedIsEnabled != 0)
        {
            int type = focused.CachedControlType;
            if (IsPotentialInput(type) && IsEditableCached(focused, type))
            {
                focusedElement = focused;
                return true;
            }
        }
        focusedElement = null;
        return false;
    }

    private static bool IsPotentialInput(int controlType) =>
        controlType == UiaIds.ControlTypeEdit ||
        controlType == UiaIds.ControlTypeDocument ||
        controlType == UiaIds.ControlTypeCustom ||
        controlType == UiaIds.ControlTypeComboBox;

    private static bool IsEditableCached(IUIAutomationElement element, int controlType)
    {
        try
        {
            if (element.GetCachedPattern(UiaIds.PatternValue) is IUIAutomationValuePattern value)
                return value.CachedIsReadOnly == 0;
        }
        catch (COMException)
        {
            // Provider does not implement ValuePattern; fall back to Edit check below.
        }

        return controlType == UiaIds.ControlTypeEdit;
    }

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
            if (IsVoiceOrDictateButtonLabel(label) || IsSendOrStopButtonLabel(label))
            {
                return true;
            }
        }
        return false;
    }

    internal static bool HasChatGptComposerButtons(IEnumerable<string> buttonNames)
    {
        bool hasDictate = false;
        bool hasSendOrStop = false;
        foreach (string name in buttonNames)
        {
            string label = Normalize(name);
            hasDictate |= IsVoiceOrDictateButtonLabel(label);
            hasSendOrStop |= IsSendOrStopButtonLabel(label);
            if (hasDictate && hasSendOrStop)
                return true;
        }
        return false;
    }

    private static bool IsVoiceOrDictateButtonLabel(string label) =>
        label is "听写" or "dictate" ||
        label.StartsWith("语音输入", StringComparison.Ordinal) ||
        label.StartsWith("voiceinput", StringComparison.Ordinal);

    private static bool IsSendOrStopButtonLabel(string label) =>
        label is "发送" or "发送消息" or "send" or "sendmessage" or
        "停止" or "停止生成" or "stop" or "stopgenerating";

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
            "chatgpt" => label is "askanything" or "askcodexanything" or "messagechatgpt" or "typeanything" or
                "询问任何问题" or "随心输入" or "随便问点什么" or "输入任何内容" or "给chatgpt发送消息" or "向chatgpt提问" ||
                label.StartsWith("askanything", StringComparison.Ordinal) ||
                label.StartsWith("随心输入", StringComparison.Ordinal) ||
                label.StartsWith("询问任何问题", StringComparison.Ordinal),
            "claude" => label is "replytoclaude" or "messageclaude" or "回复claude",
            "deepseek" => label is "messagedeepseek" or "给deepseek发送消息" ||
                label.StartsWith("描述你想要构建的内容", StringComparison.Ordinal),
            "workbuddy" => label is "messageworkbuddy" or "给workbuddy发送消息",
            _ => false
        };
        return common || specific ? 1 : 0;
    }

    private static double GetMaxComposerContainerHeight(nint window) =>
        GetWindowRect(window, out var rect) && (rect.Bottom - rect.Top) > 0
            ? (rect.Bottom - rect.Top) * 0.45
            : 360;

    private static bool HasWorkBuddyComposerControls(
        IUIAutomation uia,
        IUIAutomationElement editor,
        IUIAutomationTreeWalker walker,
        IUIAutomationCacheRequest buttonNameCacheRequest,
        double maxContainerHeight) =>
        HasComposerControls(uia, editor, walker, buttonNameCacheRequest, maxContainerHeight, HasWorkBuddyComposerButton);

    private static bool HasChatGptComposerControls(
        IUIAutomation uia,
        IUIAutomationElement editor,
        IUIAutomationTreeWalker walker,
        IUIAutomationCacheRequest buttonNameCacheRequest,
        double maxContainerHeight) =>
        HasComposerControls(uia, editor, walker, buttonNameCacheRequest, maxContainerHeight, HasChatGptComposerButtons);

    private static bool HasComposerControls(
        IUIAutomation uia,
        IUIAutomationElement editor,
        IUIAutomationTreeWalker walker,
        IUIAutomationCacheRequest buttonNameCacheRequest,
        double maxContainerHeight,
        Func<IEnumerable<string>, bool> matchesButtons)
    {
        var container = editor;
        for (int depth = 0; depth < 2; depth++)
        {
            container = walker.GetParentElement(container);
            if (container == null) return false;

            int containerType = container.CurrentControlType;
            if (containerType == UiaIds.ControlTypeWindow || containerType == UiaIds.ControlTypeDocument)
                return false;

            var bounds = container.CurrentBoundingRectangle;
            if (bounds.IsEmpty || bounds.Height <= 0 || bounds.Height > maxContainerHeight)
                return false;

            if (ContainsComposerButtons(uia, container, UiaIds.TreeScopeChildren, buttonNameCacheRequest, matchesButtons) ||
                ContainsComposerButtons(uia, container, UiaIds.TreeScopeDescendants, buttonNameCacheRequest, matchesButtons))
            {
                return true;
            }
        }
        return false;
    }

    private static bool ContainsComposerButtons(
        IUIAutomation uia,
        IUIAutomationElement container,
        int scope,
        IUIAutomationCacheRequest buttonNameCacheRequest,
        Func<IEnumerable<string>, bool> matchesButtons)
    {
        var buttonCond = uia.CreatePropertyCondition(UiaIds.PropertyControlType, UiaIds.ControlTypeButton);
        var buttons = container.FindAllBuildCache(scope, buttonCond, buttonNameCacheRequest);
        int count = Math.Min(buttons.Length, 40);
        var names = new List<string>(count);
        for (int i = 0; i < count; i++)
        {
            names.Add(buttons.GetElement(i).CachedName ?? string.Empty);
        }
        return matchesButtons(names);
    }

    private static string Normalize(string text) =>
        string.Concat(text.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    private static bool IsExcluded(string text) =>
        text.Contains("search", StringComparison.Ordinal) || text.Contains("password", StringComparison.Ordinal) ||
        text.Contains("terminal", StringComparison.Ordinal) || text.Contains("codeeditor", StringComparison.Ordinal) ||
        text.Contains("搜索", StringComparison.Ordinal) || text.Contains("密码", StringComparison.Ordinal) ||
        text.Contains("终端", StringComparison.Ordinal);

    private const uint GaRoot = 2;
    private const uint MouseEventFLeftDown = 0x0002;
    private const uint MouseEventFLeftUp = 0x0004;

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

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCursorPos(int x, int y);
}
