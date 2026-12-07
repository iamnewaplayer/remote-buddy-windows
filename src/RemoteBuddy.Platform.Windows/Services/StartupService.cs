// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Xml.Linq;
using Microsoft.Win32;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Platform.Windows.Bluetooth;

namespace RemoteBuddy.Platform.Windows.Services;

internal sealed record ScheduledTaskInfo(
    bool Exists,
    bool Enabled,
    string? CommandPath,
    string? Arguments,
    bool RunsElevated,
    string? UserSid,
    bool AccessDenied = false)
{
    public static ScheduledTaskInfo Missing { get; } = new(false, false, null, null, false, null, false);
}

internal interface IStartupBackend
{
    bool IsAdministrator();
    string? GetCurrentExecutablePath();
    string? GetCurrentUserSid();

    string? ReadRunRegistryValue();
    bool WriteRunRegistryValue(string value);
    bool DeleteRunRegistryValue();

    ScheduledTaskInfo QueryScheduledTask();
    bool RegisterElevatedScheduledTask(string taskXml, string? sddl);
    bool DeleteScheduledTask(bool promptElevationIfNeeded);
}

public static class StartupService
{
    internal const string AppName = "RemoteBuddy";
    internal const string StartupArguments = "--minimized";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private static readonly XNamespace TaskNamespace = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    internal static IStartupBackend BackendForTest { get; set; } = new WindowsStartupBackend();

    public static bool IsLaunchAtStartupEnabled() => IsLaunchAtStartupEnabled(BackendForTest);

    internal static bool IsLaunchAtStartupEnabled(IStartupBackend backend)
    {
        string? currentExe = backend.GetCurrentExecutablePath();

        var task = backend.QueryScheduledTask();
        if (task.AccessDenied)
        {
            // An admin-protected Remote Buddy startup task exists that this standard-user
            // session cannot inspect; treat startup as enabled so the UI stays consistent
            // (including when an elevated disable prompt is cancelled).
            return true;
        }
        if (task.Exists && task.Enabled && IsRegisteredPathMatch(task.CommandPath, currentExe))
        {
            return true;
        }

        string? runValue = backend.ReadRunRegistryValue();
        if (!string.IsNullOrEmpty(runValue))
        {
            string? registeredExe = ExtractExecutablePath(runValue);
            if (IsRegisteredPathMatch(registeredExe, currentExe))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Enables or disables launch at Windows logon.
    /// When running as Administrator, registers an interactive Task Scheduler logon task with
    /// <c>HighestAvailable</c> run level so Windows starts Remote Buddy elevated without UAC prompts,
    /// and removes any duplicate HKCU Run entry. When running as a standard user, manages the HKCU Run entry.
    /// </summary>
    public static bool SetLaunchAtStartup(bool enable) => SetLaunchAtStartup(enable, BackendForTest);

    internal static bool SetLaunchAtStartup(bool enable, IStartupBackend backend)
    {
        if (enable)
        {
            string? exePath = backend.GetCurrentExecutablePath();
            if (string.IsNullOrEmpty(exePath))
            {
                return false;
            }

            var existingTask = backend.QueryScheduledTask();
            if (backend.IsAdministrator())
            {
                if (existingTask.Exists && !IsOwnedScheduledTask(existingTask, exePath))
                {
                    AppLogger.Warn(
                        $"Existing scheduled task '{AppName}' points to an unrelated executable; refusing to overwrite it and falling back to HKCU Run key.",
                        "StartupService");
                }
                else if (TryRegisterElevatedTask(exePath, backend))
                {
                    backend.DeleteRunRegistryValue();
                    AppLogger.Info($"Registered elevated startup scheduled task for '{exePath}'", "StartupService");
                    return true;
                }
                else
                {
                    AppLogger.Warn("Could not register elevated startup scheduled task; falling back to HKCU Run registry key.", "StartupService");
                }
            }
            else
            {
                if (existingTask.AccessDenied)
                {
                    // Avoid writing a duplicate HKCU Run entry alongside an existing admin-protected task.
                    AppLogger.Info("Existing admin-protected startup scheduled task detected; skipping duplicate HKCU Run registration.", "StartupService");
                    return true;
                }
                if (existingTask.Exists && existingTask.Enabled && existingTask.RunsElevated &&
                    IsRegisteredPathMatch(existingTask.CommandPath, exePath))
                {
                    return true;
                }
                if (existingTask.Exists && existingTask.Enabled &&
                    IsOwnedScheduledTask(existingTask, exePath) &&
                    !IsRegisteredPathMatch(existingTask.CommandPath, exePath))
                {
                    // Another Remote Buddy copy in a different folder owns an active scheduled task.
                    // Remove it before registering the HKCU Run entry so logon does not launch both versions.
                    if (!backend.DeleteScheduledTask(promptElevationIfNeeded: true))
                    {
                        AppLogger.Warn(
                            $"Could not remove stale startup scheduled task for '{existingTask.CommandPath}'; skipping HKCU Run registration to avoid launching two versions at logon.",
                            "StartupService");
                        return false;
                    }
                    AppLogger.Info(
                        $"Removed stale startup scheduled task for '{existingTask.CommandPath}' before registering '{exePath}'.",
                        "StartupService");
                }
            }

            if (backend.WriteRunRegistryValue($"\"{exePath}\" {StartupArguments}"))
            {
                AppLogger.Info($"Registered startup run key for '{exePath}'", "StartupService");
                return true;
            }

            return false;
        }

        bool runDeleted = backend.DeleteRunRegistryValue();
        bool taskDeleted = true;
        var task = backend.QueryScheduledTask();
        if (task.Exists)
        {
            string? currentExe = backend.GetCurrentExecutablePath();
            if (!task.AccessDenied && !IsOwnedScheduledTask(task, currentExe))
            {
                AppLogger.Warn(
                    $"Existing scheduled task '{AppName}' does not belong to Remote Buddy; leaving it untouched.",
                    "StartupService");
            }
            else
            {
                taskDeleted = backend.DeleteScheduledTask(promptElevationIfNeeded: !backend.IsAdministrator());
            }
        }

        if (runDeleted && taskDeleted)
        {
            AppLogger.Info("Removed startup registration", "StartupService");
            return true;
        }

        AppLogger.Warn($"Startup removal incomplete: runDeleted={runDeleted}, taskDeleted={taskDeleted}", "StartupService");
        return false;
    }

    /// <summary>
    /// When the application is running as Administrator and has an active standard-user HKCU Run startup entry
    /// (or non-elevated scheduled task) pointing to the current executable, silently migrates it to an
    /// elevated Task Scheduler logon task so future boots start elevated without UAC prompts.
    /// </summary>
    public static bool TryUpgradeStartupToElevatedIfNeeded() => TryUpgradeStartupToElevatedIfNeeded(BackendForTest);

    internal static bool TryUpgradeStartupToElevatedIfNeeded(IStartupBackend backend)
    {
        if (!backend.IsAdministrator())
        {
            return false;
        }

        string? currentExe = backend.GetCurrentExecutablePath();
        if (string.IsNullOrEmpty(currentExe))
        {
            return false;
        }

        string? runValue = backend.ReadRunRegistryValue();
        bool hasMatchingRunEntry = !string.IsNullOrEmpty(runValue) &&
            IsRegisteredPathMatch(ExtractExecutablePath(runValue), currentExe);

        var task = backend.QueryScheduledTask();
        bool hasMatchingElevatedTask = task.Exists && !task.AccessDenied && task.Enabled && task.RunsElevated &&
            IsRegisteredPathMatch(task.CommandPath, currentExe);

        if (hasMatchingElevatedTask)
        {
            if (hasMatchingRunEntry)
            {
                backend.DeleteRunRegistryValue();
                AppLogger.Info("Removed duplicate HKCU Run startup entry already covered by elevated scheduled task.", "StartupService");
            }
            return false;
        }

        if (task.Exists && !IsOwnedScheduledTask(task, currentExe))
        {
            AppLogger.Warn(
                $"Existing scheduled task '{AppName}' points to an unrelated executable; skipping silent startup upgrade.",
                "StartupService");
            return false;
        }

        bool hasMatchingNonElevatedTask = task.Exists && !task.AccessDenied && task.Enabled && !task.RunsElevated &&
            IsRegisteredPathMatch(task.CommandPath, currentExe);

        if (!hasMatchingRunEntry && !hasMatchingNonElevatedTask)
        {
            return false;
        }

        if (!TryRegisterElevatedTask(currentExe, backend))
        {
            AppLogger.Warn("Silent startup upgrade to elevated scheduled task failed; keeping existing startup entry.", "StartupService");
            return false;
        }

        if (hasMatchingRunEntry)
        {
            backend.DeleteRunRegistryValue();
        }

        AppLogger.Info($"Silently upgraded startup registration to elevated scheduled task for '{currentExe}'", "StartupService");
        return true;
    }

    internal static bool IsOwnedScheduledTask(ScheduledTaskInfo task, string? currentExe)
    {
        if (!task.Exists || task.AccessDenied) return false;
        if (IsRegisteredPathMatch(task.CommandPath, currentExe)) return true;
        if (string.IsNullOrWhiteSpace(task.CommandPath)) return false;

        string fileName = Path.GetFileName(task.CommandPath);
        return string.Equals(fileName, "RemoteBuddy.App.exe", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(fileName, "RemoteBuddy.exe", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryRegisterElevatedTask(string exePath, IStartupBackend backend)
    {
        string? userSid = backend.GetCurrentUserSid();
        if (string.IsNullOrWhiteSpace(userSid))
        {
            return false;
        }

        string taskXml = BuildTaskXml(exePath, userSid);
        string? sddl = BuildTaskSddl(userSid);
        return backend.RegisterElevatedScheduledTask(taskXml, sddl);
    }

    internal static string BuildTaskXml(string exePath, string userSid)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(userSid);

        string normalizedExe = Path.GetFullPath(exePath);
        string? workingDir = Path.GetDirectoryName(normalizedExe);

        var execElement = new XElement(TaskNamespace + "Exec",
            new XElement(TaskNamespace + "Command", normalizedExe),
            new XElement(TaskNamespace + "Arguments", StartupArguments));
        if (!string.IsNullOrWhiteSpace(workingDir))
        {
            execElement.Add(new XElement(TaskNamespace + "WorkingDirectory", workingDir));
        }

        var doc = new XDocument(
            new XDeclaration("1.0", "utf-16", null),
            new XElement(TaskNamespace + "Task",
                new XAttribute("version", "1.2"),
                new XElement(TaskNamespace + "RegistrationInfo",
                    new XElement(TaskNamespace + "Description", "Remote Buddy Windows auto-start")),
                new XElement(TaskNamespace + "Triggers",
                    new XElement(TaskNamespace + "LogonTrigger",
                        new XElement(TaskNamespace + "Enabled", "true"),
                        new XElement(TaskNamespace + "UserId", userSid))),
                new XElement(TaskNamespace + "Principals",
                    new XElement(TaskNamespace + "Principal",
                        new XAttribute("id", "Author"),
                        new XElement(TaskNamespace + "UserId", userSid),
                        new XElement(TaskNamespace + "LogonType", "InteractiveToken"),
                        new XElement(TaskNamespace + "RunLevel", "HighestAvailable"))),
                new XElement(TaskNamespace + "Settings",
                    new XElement(TaskNamespace + "MultipleInstancesPolicy", "IgnoreNew"),
                    new XElement(TaskNamespace + "DisallowStartIfOnBatteries", "false"),
                    new XElement(TaskNamespace + "StopIfGoingOnBatteries", "false"),
                    new XElement(TaskNamespace + "AllowHardTerminate", "false"),
                    new XElement(TaskNamespace + "StartWhenAvailable", "false"),
                    new XElement(TaskNamespace + "RunOnlyIfNetworkAvailable", "false"),
                    new XElement(TaskNamespace + "AllowStartOnDemand", "true"),
                    new XElement(TaskNamespace + "Enabled", "true"),
                    new XElement(TaskNamespace + "Hidden", "false"),
                    new XElement(TaskNamespace + "RunOnlyIfIdle", "false"),
                    new XElement(TaskNamespace + "WakeToRun", "false"),
                    new XElement(TaskNamespace + "ExecutionTimeLimit", "PT0S"),
                    new XElement(TaskNamespace + "Priority", "7")),
                new XElement(TaskNamespace + "Actions",
                    new XAttribute("Context", "Author"),
                    execElement)));

        return doc.ToString();
    }

    internal static string? BuildTaskSddl(string userSid)
    {
        if (string.IsNullOrWhiteSpace(userSid)) return null;
        try
        {
            // Validate SID syntax so malformed values are never interpolated into SDDL.
            var sid = new SecurityIdentifier(userSid);
            // SYSTEM and Administrators get full control; the current user gets read-only access
            // so standard-user instances can inspect startup status without being able to modify the elevated task.
            return $"D:(A;;FA;;;SY)(A;;FA;;;BA)(A;;FR;;;{sid.Value})";
        }
        catch
        {
            return null;
        }
    }

    internal static ScheduledTaskInfo ParseTaskXml(string xml, bool taskEnabled)
    {
        if (string.IsNullOrWhiteSpace(xml))
        {
            return ScheduledTaskInfo.Missing;
        }

        try
        {
            var doc = XDocument.Parse(xml);
            var exec = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Exec");
            string? rawCommand = exec?.Elements().FirstOrDefault(e => e.Name.LocalName == "Command")?.Value?.Trim();
            string? commandPath = string.IsNullOrWhiteSpace(rawCommand) ? null : rawCommand.Trim('"');
            string? arguments = exec?.Elements().FirstOrDefault(e => e.Name.LocalName == "Arguments")?.Value?.Trim();

            var principal = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Principal");
            string? runLevel = principal?.Elements().FirstOrDefault(e => e.Name.LocalName == "RunLevel")?.Value?.Trim();
            bool runsElevated = string.Equals(runLevel, "HighestAvailable", StringComparison.OrdinalIgnoreCase);

            string? userSid = principal?.Elements().FirstOrDefault(e => e.Name.LocalName == "UserId")?.Value?.Trim()
                ?? doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "LogonTrigger")
                    ?.Elements().FirstOrDefault(e => e.Name.LocalName == "UserId")?.Value?.Trim();

            var settingsEnabledEl = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Settings")
                ?.Elements().FirstOrDefault(e => e.Name.LocalName == "Enabled");
            bool settingsEnabled = settingsEnabledEl == null ||
                !string.Equals(settingsEnabledEl.Value?.Trim(), "false", StringComparison.OrdinalIgnoreCase);

            return new ScheduledTaskInfo(
                Exists: true,
                Enabled: taskEnabled && settingsEnabled,
                CommandPath: commandPath,
                Arguments: arguments,
                RunsElevated: runsElevated,
                UserSid: userSid);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Failed to parse scheduled task XML: {ex.Message}", "StartupService");
            return new ScheduledTaskInfo(Exists: true, Enabled: false, CommandPath: null, Arguments: null, RunsElevated: false, UserSid: null);
        }
    }

    internal static string? ExtractExecutablePath(string? registryValue)
    {
        if (string.IsNullOrWhiteSpace(registryValue)) return null;
        string trimmed = registryValue.Trim();
        if (trimmed.StartsWith('"'))
        {
            int endQuote = trimmed.IndexOf('"', 1);
            return endQuote > 1 ? trimmed[1..endQuote].Trim() : null;
        }

        const string minimizedFlag = " --minimized";
        if (trimmed.EndsWith(minimizedFlag, StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^minimizedFlag.Length].TrimEnd();
        }

        int exeIndex = trimmed.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exeIndex >= 0)
        {
            int afterExe = exeIndex + 4;
            if (afterExe == trimmed.Length || char.IsWhiteSpace(trimmed[afterExe]))
            {
                return trimmed[..afterExe].Trim();
            }
        }

        int space = trimmed.IndexOf(' ');
        return space > 0 ? trimmed[..space] : trimmed;
    }

    private static bool IsRegisteredPathMatch(string? registeredPath, string? currentExe)
    {
        if (string.IsNullOrWhiteSpace(registeredPath)) return false;
        if (string.IsNullOrWhiteSpace(currentExe)) return true;

        try
        {
            return string.Equals(Path.GetFullPath(registeredPath), Path.GetFullPath(currentExe), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return string.Equals(registeredPath, currentExe, StringComparison.OrdinalIgnoreCase);
        }
    }

    private sealed class WindowsStartupBackend : IStartupBackend
    {
        private const int TaskCreateOrUpdate = 6;
        private const int TaskLogonInteractiveToken = 3;
        private const int ErrorFileNotFoundHResult = unchecked((int)0x80070002);
        private const int ErrorPathNotFoundHResult = unchecked((int)0x80070003);
        private const int ErrorAccessDeniedHResult = unchecked((int)0x80070005);
        private const int ErrorInvalidArgHResult = unchecked((int)0x80070057);
        private const int ErrorInvalidSecurityDescrHResult = unchecked((int)0x8007053A);
        private const int Win32ErrorCancelled = 1223;

        public bool IsAdministrator() => BluetoothAdapterHelper.IsAdministrator();

        public string? GetCurrentExecutablePath() =>
            Environment.ProcessPath
            ?? Process.GetCurrentProcess().MainModule?.FileName
            ?? Path.Combine(AppContext.BaseDirectory, "RemoteBuddy.exe");

        public string? GetCurrentUserSid()
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                return identity.User?.Value;
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Failed to read current Windows user SID: {ex.Message}", "StartupService");
                return null;
            }
        }

        public string? ReadRunRegistryValue()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
                return key?.GetValue(AppName) as string;
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Failed to query Run registry key: {ex.Message}", "StartupService");
                return null;
            }
        }

        public bool WriteRunRegistryValue(string value)
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, true);
                if (key == null) return false;
                key.SetValue(AppName, value);
                return true;
            }
            catch (Exception ex)
            {
                AppLogger.Error($"Failed to write startup run key: {ex.Message}", ex, "StartupService");
                return false;
            }
        }

        public bool DeleteRunRegistryValue()
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, true);
                key?.DeleteValue(AppName, false);
                return true;
            }
            catch (Exception ex)
            {
                AppLogger.Error($"Failed to remove startup run key: {ex.Message}", ex, "StartupService");
                return false;
            }
        }

        public ScheduledTaskInfo QueryScheduledTask()
        {
            object? serviceObj = null;
            object? folderObj = null;
            object? taskObj = null;
            try
            {
                if (!TryConnectTaskScheduler(out serviceObj, out folderObj))
                {
                    return ScheduledTaskInfo.Missing;
                }

                dynamic folder = folderObj!;
                dynamic task = folder.GetTask(AppName);
                taskObj = task;
                bool enabled = (bool)task.Enabled;
                string xml = (string)task.Xml;
                return ParseTaskXml(xml, enabled);
            }
            catch (FileNotFoundException)
            {
                return ScheduledTaskInfo.Missing;
            }
            catch (DirectoryNotFoundException)
            {
                return ScheduledTaskInfo.Missing;
            }
            catch (UnauthorizedAccessException)
            {
                return new ScheduledTaskInfo(Exists: true, Enabled: false, CommandPath: null, Arguments: null, RunsElevated: true, UserSid: null, AccessDenied: true);
            }
            catch (COMException ex) when (ex.HResult is ErrorFileNotFoundHResult or ErrorPathNotFoundHResult)
            {
                return ScheduledTaskInfo.Missing;
            }
            catch (COMException ex) when (ex.HResult == ErrorAccessDeniedHResult)
            {
                return new ScheduledTaskInfo(Exists: true, Enabled: false, CommandPath: null, Arguments: null, RunsElevated: true, UserSid: null, AccessDenied: true);
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Failed to query startup scheduled task: {ex.Message}", "StartupService");
                return ScheduledTaskInfo.Missing;
            }
            finally
            {
                ReleaseComObject(taskObj);
                ReleaseComObject(folderObj);
                ReleaseComObject(serviceObj);
            }
        }

        public bool RegisterElevatedScheduledTask(string taskXml, string? sddl)
        {
            object? serviceObj = null;
            object? folderObj = null;
            object? registeredObj = null;
            try
            {
                if (!TryConnectTaskScheduler(out serviceObj, out folderObj))
                {
                    return false;
                }

                dynamic folder = folderObj!;
                try
                {
                    registeredObj = folder.RegisterTask(
                        AppName,
                        taskXml,
                        TaskCreateOrUpdate,
                        null,
                        null,
                        TaskLogonInteractiveToken,
                        sddl);
                    return true;
                }
                catch (COMException ex) when (sddl != null && ex.HResult is ErrorInvalidArgHResult or ErrorInvalidSecurityDescrHResult)
                {
                    AppLogger.Warn($"Scheduled task rejected explicit SDDL (0x{ex.HResult:X8}); retrying with default descriptor.", "StartupService");
                    registeredObj = folder.RegisterTask(
                        AppName,
                        taskXml,
                        TaskCreateOrUpdate,
                        null,
                        null,
                        TaskLogonInteractiveToken,
                        null);
                    return true;
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error($"Failed to register elevated startup scheduled task: {ex.Message}", ex, "StartupService");
                return false;
            }
            finally
            {
                ReleaseComObject(registeredObj);
                ReleaseComObject(folderObj);
                ReleaseComObject(serviceObj);
            }
        }

        public bool DeleteScheduledTask(bool promptElevationIfNeeded)
        {
            object? serviceObj = null;
            object? folderObj = null;
            try
            {
                if (!TryConnectTaskScheduler(out serviceObj, out folderObj))
                {
                    return false;
                }

                dynamic folder = folderObj!;
                folder.DeleteTask(AppName, 0);
                return true;
            }
            catch (FileNotFoundException)
            {
                return true;
            }
            catch (DirectoryNotFoundException)
            {
                return true;
            }
            catch (COMException ex) when (ex.HResult is ErrorFileNotFoundHResult or ErrorPathNotFoundHResult)
            {
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                return promptElevationIfNeeded && TryDeleteScheduledTaskElevated();
            }
            catch (COMException ex) when (ex.HResult == ErrorAccessDeniedHResult)
            {
                return promptElevationIfNeeded && TryDeleteScheduledTaskElevated();
            }
            catch (Exception ex)
            {
                AppLogger.Error($"Failed to delete startup scheduled task: {ex.Message}", ex, "StartupService");
                return false;
            }
            finally
            {
                ReleaseComObject(folderObj);
                ReleaseComObject(serviceObj);
            }
        }

        private static bool TryDeleteScheduledTaskElevated()
        {
            try
            {
                string schtasks = Path.Combine(Environment.SystemDirectory, "schtasks.exe");
                using var proc = Process.Start(new ProcessStartInfo
                {
                    FileName = schtasks,
                    Arguments = $"/Delete /TN \"{AppName}\" /F",
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                });
                if (proc == null) return false;
                if (!proc.WaitForExit(15000)) return false;
                return proc.ExitCode == 0;
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == Win32ErrorCancelled)
            {
                AppLogger.Info("User cancelled elevation prompt while removing elevated startup task.", "StartupService");
                return false;
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Elevated scheduled task deletion failed: {ex.Message}", "StartupService");
                return false;
            }
        }

        private static bool TryConnectTaskScheduler(out object? serviceObj, out object? folderObj)
        {
            serviceObj = null;
            folderObj = null;
            var serviceType = Type.GetTypeFromProgID("Schedule.Service");
            if (serviceType == null)
            {
                return false;
            }

            serviceObj = Activator.CreateInstance(serviceType);
            if (serviceObj == null)
            {
                return false;
            }

            dynamic service = serviceObj;
            service.Connect();
            folderObj = service.GetFolder(@"\");
            return folderObj != null;
        }

        private static void ReleaseComObject(object? comObj)
        {
            if (comObj != null && Marshal.IsComObject(comObj))
            {
                try { Marshal.FinalReleaseComObject(comObj); } catch { }
            }
        }
    }
}
