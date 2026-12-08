// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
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

        double maxContainerHeight = GetMaxComposerContainerHeight(target.Window);
        var composer = SelectComposerFromCollection(
            target,
            candidates,
            walker,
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
            AppLogger.Info($"Application integration search: app={target.IntegrationId}, candidates={candidates.Count}, matching={matchingControls}, ambiguous={ambiguous}", "AppComposerFocus");
            return AppFocusResult.ComposerUnavailable;
        }

        return FocusResolvedComposer(target, composer, CheckTarget, elapsed);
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
        Func<AppFocusResult?> checkTarget,
        Stopwatch elapsed)
    {
        StoreCachedComposer(target, composer);
        var result = TryFocusElement(target, composer, checkTarget, out string focusMethod);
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

    private AppFocusResult? TryFindComposerByBottomProbe(
        AppFocusTarget target,
        TreeWalker walker,
        Func<AppFocusResult?> checkTarget,
        Stopwatch elapsed)
    {
        if (!GetWindowRect(target.Window, out var rect))
            return null;

        int windowHeight = rect.Bottom - rect.Top;
        double maxContainerHeight = windowHeight * 0.45;
        var probes = BuildBottomComposerProbePoints(
            rect.Left, rect.Top, rect.Right, rect.Bottom, GetDpiScale(target.Window));
        if (probes.Count == 0)
            return null;

        bool isWorkBuddy = target.IntegrationId == "workbuddy";
        Condition subtreeCondition = new AndCondition(
            BuildInputCondition(isWorkBuddy),
            new PropertyCondition(AutomationElement.IsEnabledProperty, true),
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false));

        long totalFromPointMs = 0;
        long totalSubtreeMs = 0;
        for (int index = 0; index < probes.Count; index++)
        {
            if (checkTarget() is { } duringProbe) return duringProbe;

            var (x, y) = probes[index];
            nint hwndAtPoint = WindowFromPoint(new POINT { X = x, Y = y });
            if (hwndAtPoint == 0 || GetAncestor(hwndAtPoint, GaRoot) != target.Window)
                continue;

            long t0 = elapsed.ElapsedMilliseconds;
            AutomationElement? hit;
            try
            {
                hit = AutomationElement.FromPoint(new System.Windows.Point(x, y));
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or COMException or
                InvalidOperationException or UnauthorizedAccessException or ArgumentException)
            {
                totalFromPointMs += elapsed.ElapsedMilliseconds - t0;
                continue;
            }
            totalFromPointMs += elapsed.ElapsedMilliseconds - t0;

            if (hit == null) continue;

            try
            {
                if (hit.Current.ProcessId != target.ProcessId)
                    continue;

                AutomationElement? current = hit;
                for (int depth = 0; current != null && depth <= 3; depth++)
                {
                    if (checkTarget() is { } duringWalk) return duringWalk;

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
                            AppLogger.Info($"Application integration bottom probe hit: app={target.IntegrationId}, probe={index}, depth={depth}, fromPointMs={totalFromPointMs}, subtreeMs={totalSubtreeMs}, elapsedMs={elapsed.ElapsedMilliseconds}", "AppComposerFocus");
                            return FocusResolvedComposer(target, current, checkTarget, elapsed);
                        }
                    }

                    var bounds = item.BoundingRectangle;
                    if (type != ControlType.Text && type != ControlType.Button && type != ControlType.Image &&
                        !bounds.IsEmpty && bounds.Height > 0 && bounds.Height <= maxContainerHeight)
                    {
                        long s0 = elapsed.ElapsedMilliseconds;
                        var subtreeCandidates = current.FindAll(TreeScope.Descendants, subtreeCondition);
                        var found = SelectComposerFromCollection(
                            target,
                            subtreeCandidates,
                            walker,
                            12,
                            isWorkBuddy,
                            maxContainerHeight,
                            () => IsForeground(target),
                            logCandidates: false,
                            out _,
                            out _);
                        totalSubtreeMs += elapsed.ElapsedMilliseconds - s0;
                        if (found != null)
                        {
                            AppLogger.Info($"Application integration bottom probe hit: app={target.IntegrationId}, probe={index}, subtreeDepth={depth}, fromPointMs={totalFromPointMs}, subtreeMs={totalSubtreeMs}, elapsedMs={elapsed.ElapsedMilliseconds}", "AppComposerFocus");
                            return FocusResolvedComposer(target, found, checkTarget, elapsed);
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

        AppLogger.Info($"Application integration bottom probe miss: app={target.IntegrationId}, probes={probes.Count}, fromPointMs={totalFromPointMs}, subtreeMs={totalSubtreeMs}, elapsedMs={elapsed.ElapsedMilliseconds}", "AppComposerFocus");
        return null;
    }

    private static AutomationElement? SelectComposerFromCollection(
        AppFocusTarget target,
        AutomationElementCollection candidates,
        TreeWalker walker,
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

        if (isWorkBuddy)
        {
            var validEdits = new List<(AutomationElement Element, int ExplicitScore, double Bottom)>();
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
                double bottom = item.BoundingRectangle.IsEmpty ? double.NaN : item.BoundingRectangle.Bottom;
                validEdits.Add((element, explicitScore, bottom));
                matchingControls++;
                if (logCandidates && matchingControls <= 4)
                {
                    AppLogger.Info(
                        $"Application integration candidate: app={target.IntegrationId}, type={type.ProgrammaticName}, focusable={item.IsKeyboardFocusable}, explicit={explicitScore > 0}",
                        "AppComposerFocus");
                }
            }

            if (validEdits.Count == 0) return null;
            if (validEdits.Count == 1) return validEdits[0].Element;

            var scored = new List<WorkBuddyEditCandidate>(validEdits.Count);
            for (int i = 0; i < validEdits.Count; i++)
            {
                var entry = validEdits[i];
                bool hasButton = entry.ExplicitScore == 0 && checkForeground() &&
                    HasWorkBuddyComposerControls(entry.Element, walker, maxContainerHeight);
                scored.Add(new WorkBuddyEditCandidate(i, entry.ExplicitScore > 0, hasButton, entry.Bottom));
            }

            int winnerIndex = SelectWorkBuddyCandidateIndex(scored);
            return winnerIndex >= 0 ? validEdits[winnerIndex].Element : null;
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
            if (!cur.IsEnabled || cur.IsOffscreen)
            {
                AppLogger.Info(
                    $"Application integration cache evict: app={target.IntegrationId}, reason=validation, enabled={cur.IsEnabled}, offscreen={cur.IsOffscreen}, elapsedMs={elapsed.ElapsedMilliseconds}",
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

            var focusResult = TryFocusElement(target, cached, checkTarget, out string focusMethod);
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
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException or
            InvalidOperationException or UnauthorizedAccessException or ArgumentException)
        {
            AppLogger.Info(
                $"Application integration cache evict: app={target.IntegrationId}, reason=exception, exType={ex.GetType().Name}, code=0x{ex.HResult:X8}, elapsedMs={elapsed.ElapsedMilliseconds}",
                "AppComposerFocus");
        }

        EvictCachedComposer(target);
        return null;
    }

    private static AppFocusResult TryFocusElement(
        AppFocusTarget target,
        AutomationElement composer,
        Func<AppFocusResult?> checkTarget,
        out string focusMethod)
    {
        focusMethod = "none";
        if (checkTarget() is { } beforeFocus) return beforeFocus;
        if (HasEditableFocus(out _))
        {
            focusMethod = "existingInput";
            return AppFocusResult.ExistingInput;
        }

        ControlType? controlType = null;
        try
        {
            controlType = composer.Current.ControlType;
            composer.SetFocus();
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (checkTarget() is { } afterFocus) return afterFocus;
                if (composer.Current.HasKeyboardFocus || FocusIsWithin(composer))
                {
                    focusMethod = "setFocus";
                    return AppFocusResult.ComposerFocused;
                }
                if (attempt < 2) Thread.Sleep(15);
            }
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException or
            InvalidOperationException or UnauthorizedAccessException or ArgumentException)
        {
            if (controlType == null)
            {
                return AppFocusResult.ComposerUnavailable;
            }
        }

        if (checkTarget() is { } beforeClick) return beforeClick;
        if (controlType != ControlType.Edit)
            return AppFocusResult.ComposerUnavailable;

        if (!TryGetClickPointForElement(composer, out int clickX, out int clickY))
            return AppFocusResult.ComposerUnavailable;

        nint hwndAtPoint = WindowFromPoint(new POINT { X = clickX, Y = clickY });
        if (hwndAtPoint == 0 || GetAncestor(hwndAtPoint, GaRoot) != target.Window)
            return AppFocusResult.ComposerUnavailable;

        if (checkTarget() is { } beforeSendClick) return beforeSendClick;
        if (HasEditableFocus(out _))
        {
            focusMethod = "existingInput";
            return AppFocusResult.ExistingInput;
        }

        if (!SendSyntheticLeftClickPreservingCursor(clickX, clickY))
            return AppFocusResult.ComposerUnavailable;

        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (checkTarget() is { } afterClick) return afterClick;
            if (composer.Current.HasKeyboardFocus || FocusIsWithin(composer) || HasEditableFocus(out _))
            {
                focusMethod = "clickFallback";
                return AppFocusResult.ComposerFocused;
            }
            if (attempt < 3) Thread.Sleep(15);
        }

        return AppFocusResult.ComposerUnavailable;
    }

    private static bool TryGetClickPointForElement(AutomationElement composer, out int x, out int y)
    {
        try
        {
            if (composer.TryGetClickablePoint(out var clickable) &&
                double.IsFinite(clickable.X) && double.IsFinite(clickable.Y))
            {
                x = (int)Math.Round(clickable.X);
                y = (int)Math.Round(clickable.Y);
                return true;
            }
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException or
            InvalidOperationException or ArgumentException)
        {
            // Fall back to bounding rectangle center below.
        }

        try
        {
            var rect = composer.Current.BoundingRectangle;
            return TryComputeClickPoint(rect.Left, rect.Top, rect.Width, rect.Height, out x, out y);
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException or
            InvalidOperationException or ArgumentException)
        {
            x = 0;
            y = 0;
            return false;
        }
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

    private static double GetMaxComposerContainerHeight(nint window) =>
        GetWindowRect(window, out var rect) && (rect.Bottom - rect.Top) > 0
            ? (rect.Bottom - rect.Top) * 0.45
            : 360;

    private static bool HasWorkBuddyComposerControls(AutomationElement editor, TreeWalker walker, double maxContainerHeight)
    {
        var container = editor;
        for (int depth = 0; depth < 2; depth++)
        {
            container = walker.GetParent(container);
            if (container == null) return false;
            var cur = container.Current;
            var containerType = cur.ControlType;
            if (containerType == ControlType.Window || containerType == ControlType.Document)
                return false;

            var bounds = cur.BoundingRectangle;
            if (bounds.IsEmpty || bounds.Height <= 0 || bounds.Height > maxContainerHeight)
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

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCursorPos(int x, int y);
}
