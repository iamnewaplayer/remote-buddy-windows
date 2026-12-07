// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Xml.Linq;
using RemoteBuddy.App.Services;
using RemoteBuddy.Platform.Windows.Services;
using Xunit;

namespace RemoteBuddy.Tests;

public class StartupServiceTests
{
    private const string SampleSid = "S-1-5-21-3623811015-3361044348-30300820-1013";

    private sealed class FakeStartupBackend : IStartupBackend
    {
        public bool Admin { get; set; }
        public string? CurrentExe { get; set; } = @"D:\Tools\RemoteBuddy\RemoteBuddy.App.exe";
        public string? UserSid { get; set; } = SampleSid;
        public string? RunRegistryValue { get; set; }
        public ScheduledTaskInfo ScheduledTask { get; set; } = ScheduledTaskInfo.Missing;

        public bool RegisterTaskSucceeds { get; set; } = true;
        public bool DeleteTaskSucceeds { get; set; } = true;
        public bool WriteRunSucceeds { get; set; } = true;
        public bool DeleteRunSucceeds { get; set; } = true;

        public int RegisterTaskCalls { get; private set; }
        public int DeleteTaskCalls { get; private set; }
        public bool? LastDeleteTaskPromptElevation { get; private set; }
        public int WriteRunCalls { get; private set; }
        public int DeleteRunCalls { get; private set; }
        public string? LastRegisteredXml { get; private set; }
        public string? LastRegisteredSddl { get; private set; }

        public bool IsAdministrator() => Admin;
        public string? GetCurrentExecutablePath() => CurrentExe;
        public string? GetCurrentUserSid() => UserSid;
        public string? ReadRunRegistryValue() => RunRegistryValue;

        public bool WriteRunRegistryValue(string value)
        {
            WriteRunCalls++;
            if (!WriteRunSucceeds) return false;
            RunRegistryValue = value;
            return true;
        }

        public bool DeleteRunRegistryValue()
        {
            DeleteRunCalls++;
            if (!DeleteRunSucceeds) return false;
            RunRegistryValue = null;
            return true;
        }

        public ScheduledTaskInfo QueryScheduledTask() => ScheduledTask;

        public bool RegisterElevatedScheduledTask(string taskXml, string? sddl)
        {
            RegisterTaskCalls++;
            LastRegisteredXml = taskXml;
            LastRegisteredSddl = sddl;
            if (!RegisterTaskSucceeds) return false;
            ScheduledTask = StartupService.ParseTaskXml(taskXml, taskEnabled: true);
            return true;
        }

        public bool DeleteScheduledTask(bool promptElevationIfNeeded)
        {
            DeleteTaskCalls++;
            LastDeleteTaskPromptElevation = promptElevationIfNeeded;
            if (!DeleteTaskSucceeds) return false;
            ScheduledTask = ScheduledTaskInfo.Missing;
            return true;
        }
    }

    [Fact]
    public void BuildTaskXml_SetsRequiredElevatedLogonAndReliabilitySettings()
    {
        string exe = @"D:\Tools\Remote & Buddy\中文目录\RemoteBuddy.App.exe";
        string xml = StartupService.BuildTaskXml(exe, SampleSid);

        var doc = XDocument.Parse(xml);
        string? ElementValue(string name) => doc.Descendants().FirstOrDefault(e => e.Name.LocalName == name)?.Value;

        Assert.Equal("InteractiveToken", ElementValue("LogonType"));
        Assert.Equal("HighestAvailable", ElementValue("RunLevel"));
        Assert.Equal("PT0S", ElementValue("ExecutionTimeLimit"));
        Assert.Equal("false", ElementValue("DisallowStartIfOnBatteries"));
        Assert.Equal("false", ElementValue("StopIfGoingOnBatteries"));
        Assert.Equal("IgnoreNew", ElementValue("MultipleInstancesPolicy"));
        Assert.Equal(StartupService.StartupArguments, ElementValue("Arguments"));
        Assert.Equal(Path.GetFullPath(exe), ElementValue("Command"));
        Assert.Equal(Path.GetDirectoryName(Path.GetFullPath(exe)), ElementValue("WorkingDirectory"));

        var parsed = StartupService.ParseTaskXml(xml, taskEnabled: true);
        Assert.True(parsed.Exists);
        Assert.True(parsed.Enabled);
        Assert.True(parsed.RunsElevated);
        Assert.Equal(Path.GetFullPath(exe), parsed.CommandPath);
        Assert.Equal(StartupService.StartupArguments, parsed.Arguments);
        Assert.Equal(SampleSid, parsed.UserSid);
    }

    [Fact]
    public void BuildTaskSddl_GrantsReadOnlyToCurrentUserAndRejectsMalformedSid()
    {
        string? sddl = StartupService.BuildTaskSddl(SampleSid);
        Assert.Equal($"D:(A;;FA;;;SY)(A;;FA;;;BA)(A;;FR;;;{SampleSid})", sddl);
        Assert.Null(StartupService.BuildTaskSddl("not-a-sid)(A;;FA;;;WD"));
        Assert.Null(StartupService.BuildTaskSddl(""));
    }

    [Fact]
    public void SetLaunchAtStartup_AsAdmin_RegistersElevatedTaskAndCleansRunKey()
    {
        var backend = new FakeStartupBackend
        {
            Admin = true,
            RunRegistryValue = "\"D:\\Tools\\RemoteBuddy\\RemoteBuddy.App.exe\" --minimized"
        };

        Assert.True(StartupService.SetLaunchAtStartup(true, backend));
        Assert.Equal(1, backend.RegisterTaskCalls);
        Assert.Equal(1, backend.DeleteRunCalls);
        Assert.Equal(0, backend.WriteRunCalls);
        Assert.Null(backend.RunRegistryValue);
        Assert.True(backend.ScheduledTask.Exists);
        Assert.True(backend.ScheduledTask.RunsElevated);
        Assert.Equal($"D:(A;;FA;;;SY)(A;;FA;;;BA)(A;;FR;;;{SampleSid})", backend.LastRegisteredSddl);
        Assert.True(StartupService.IsLaunchAtStartupEnabled(backend));
    }

    [Fact]
    public void SetLaunchAtStartup_AsAdmin_FallsBackToRunKeyIfTaskRegistrationFails()
    {
        var backend = new FakeStartupBackend
        {
            Admin = true,
            RegisterTaskSucceeds = false
        };

        Assert.True(StartupService.SetLaunchAtStartup(true, backend));
        Assert.Equal(1, backend.RegisterTaskCalls);
        Assert.Equal(1, backend.WriteRunCalls);
        Assert.Equal("\"D:\\Tools\\RemoteBuddy\\RemoteBuddy.App.exe\" --minimized", backend.RunRegistryValue);
        Assert.True(StartupService.IsLaunchAtStartupEnabled(backend));
    }

    [Fact]
    public void SetLaunchAtStartup_AsStandardUser_UsesRunKeyAndAvoidsDuplicateRegistrationWhenTaskExistsOrAccessDenied()
    {
        var backend = new FakeStartupBackend { Admin = false };

        Assert.True(StartupService.SetLaunchAtStartup(true, backend));
        Assert.Equal(0, backend.RegisterTaskCalls);
        Assert.Equal(1, backend.WriteRunCalls);
        Assert.Equal("\"D:\\Tools\\RemoteBuddy\\RemoteBuddy.App.exe\" --minimized", backend.RunRegistryValue);

        var elevatedBackend = new FakeStartupBackend
        {
            Admin = false,
            ScheduledTask = new ScheduledTaskInfo(true, true, @"D:\Tools\RemoteBuddy\RemoteBuddy.App.exe", "--minimized", true, SampleSid)
        };
        Assert.True(StartupService.SetLaunchAtStartup(true, elevatedBackend));
        Assert.Equal(0, elevatedBackend.WriteRunCalls);
        Assert.Null(elevatedBackend.RunRegistryValue);

        // When Task Scheduler returns AccessDenied to a standard user, treat as existing admin-protected task
        // and never write a duplicate HKCU Run entry.
        var accessDeniedBackend = new FakeStartupBackend
        {
            Admin = false,
            ScheduledTask = new ScheduledTaskInfo(true, false, null, null, true, null, AccessDenied: true)
        };
        Assert.True(StartupService.IsLaunchAtStartupEnabled(accessDeniedBackend));
        Assert.True(StartupService.SetLaunchAtStartup(true, accessDeniedBackend));
        Assert.Equal(0, accessDeniedBackend.WriteRunCalls);
        Assert.Null(accessDeniedBackend.RunRegistryValue);
    }

    [Fact]
    public void SetLaunchAtStartup_AsStandardUser_RemovesStaleOtherDirectoryTaskBeforeWritingRunKey()
    {
        var staleTask = new ScheduledTaskInfo(true, true, @"D:\Tools\RemoteBuddy-v1\RemoteBuddy.App.exe", "--minimized", true, SampleSid);
        var backend = new FakeStartupBackend
        {
            Admin = false,
            CurrentExe = @"D:\Tools\RemoteBuddy-v2\RemoteBuddy.App.exe",
            ScheduledTask = staleTask
        };

        Assert.False(StartupService.IsLaunchAtStartupEnabled(backend));
        Assert.True(StartupService.SetLaunchAtStartup(true, backend));
        Assert.Equal(1, backend.DeleteTaskCalls);
        Assert.True(backend.LastDeleteTaskPromptElevation);
        Assert.False(backend.ScheduledTask.Exists);
        Assert.Equal(1, backend.WriteRunCalls);
        Assert.Equal("\"D:\\Tools\\RemoteBuddy-v2\\RemoteBuddy.App.exe\" --minimized", backend.RunRegistryValue);
        Assert.True(StartupService.IsLaunchAtStartupEnabled(backend));
    }

    [Fact]
    public void SetLaunchAtStartup_AsStandardUser_AbortsRunWriteWhenStaleTaskRemovalIsCancelled()
    {
        var staleTask = new ScheduledTaskInfo(true, true, @"D:\Tools\RemoteBuddy-v1\RemoteBuddy.App.exe", "--minimized", true, SampleSid);
        var backend = new FakeStartupBackend
        {
            Admin = false,
            CurrentExe = @"D:\Tools\RemoteBuddy-v2\RemoteBuddy.App.exe",
            ScheduledTask = staleTask,
            DeleteTaskSucceeds = false
        };

        Assert.False(StartupService.SetLaunchAtStartup(true, backend));
        Assert.Equal(1, backend.DeleteTaskCalls);
        Assert.True(backend.LastDeleteTaskPromptElevation);
        Assert.Equal(0, backend.WriteRunCalls);
        Assert.Null(backend.RunRegistryValue);
        Assert.True(backend.ScheduledTask.Exists);
        Assert.False(StartupService.IsLaunchAtStartupEnabled(backend));
    }

    [Fact]
    public void SetLaunchAtStartup_AsStandardUser_LeavesDisabledOrThirdPartyTaskUntouched()
    {
        var disabledStaleTask = new ScheduledTaskInfo(true, false, @"D:\Tools\RemoteBuddy-v1\RemoteBuddy.App.exe", "--minimized", true, SampleSid);
        var disabledBackend = new FakeStartupBackend
        {
            Admin = false,
            CurrentExe = @"D:\Tools\RemoteBuddy-v2\RemoteBuddy.App.exe",
            ScheduledTask = disabledStaleTask
        };

        Assert.True(StartupService.SetLaunchAtStartup(true, disabledBackend));
        Assert.Equal(0, disabledBackend.DeleteTaskCalls);
        Assert.Equal(1, disabledBackend.WriteRunCalls);

        var thirdPartyTask = new ScheduledTaskInfo(true, true, @"C:\ThirdParty\OtherTool.exe", "", true, SampleSid);
        var thirdPartyBackend = new FakeStartupBackend
        {
            Admin = false,
            CurrentExe = @"D:\Tools\RemoteBuddy-v2\RemoteBuddy.App.exe",
            ScheduledTask = thirdPartyTask
        };

        Assert.True(StartupService.SetLaunchAtStartup(true, thirdPartyBackend));
        Assert.Equal(0, thirdPartyBackend.DeleteTaskCalls);
        Assert.Equal(1, thirdPartyBackend.WriteRunCalls);
    }

    [Fact]
    public void SetLaunchAtStartup_Disable_HandlesAccessDeniedAndPreservesEnabledStateOnCancel()
    {
        var adminBackend = new FakeStartupBackend
        {
            Admin = true,
            RunRegistryValue = "\"D:\\Tools\\RemoteBuddy\\RemoteBuddy.App.exe\" --minimized",
            ScheduledTask = new ScheduledTaskInfo(true, true, @"D:\Tools\RemoteBuddy\RemoteBuddy.App.exe", "--minimized", true, SampleSid)
        };

        Assert.True(StartupService.SetLaunchAtStartup(false, adminBackend));
        Assert.Equal(1, adminBackend.DeleteRunCalls);
        Assert.Equal(1, adminBackend.DeleteTaskCalls);
        Assert.False(adminBackend.LastDeleteTaskPromptElevation);
        Assert.False(StartupService.IsLaunchAtStartupEnabled(adminBackend));

        var userCancelAccessDeniedBackend = new FakeStartupBackend
        {
            Admin = false,
            DeleteTaskSucceeds = false,
            ScheduledTask = new ScheduledTaskInfo(true, false, null, null, true, null, AccessDenied: true)
        };

        Assert.False(StartupService.SetLaunchAtStartup(false, userCancelAccessDeniedBackend));
        Assert.True(userCancelAccessDeniedBackend.LastDeleteTaskPromptElevation);
        // Re-reading enabled state after cancelled UAC must still report true.
        Assert.True(StartupService.IsLaunchAtStartupEnabled(userCancelAccessDeniedBackend));
    }

    [Fact]
    public void SetLaunchAtStartup_AndUpgrade_DoNotOverwriteOrDeleteUnrelatedThirdPartyTask()
    {
        var thirdPartyTask = new ScheduledTaskInfo(true, true, @"C:\ThirdParty\OtherTool.exe", "", false, SampleSid);

        var enableBackend = new FakeStartupBackend
        {
            Admin = true,
            ScheduledTask = thirdPartyTask
        };
        Assert.True(StartupService.SetLaunchAtStartup(true, enableBackend));
        Assert.Equal(0, enableBackend.RegisterTaskCalls);
        Assert.Equal(1, enableBackend.WriteRunCalls);

        var disableBackend = new FakeStartupBackend
        {
            Admin = true,
            RunRegistryValue = "\"D:\\Tools\\RemoteBuddy\\RemoteBuddy.App.exe\" --minimized",
            ScheduledTask = thirdPartyTask
        };
        Assert.True(StartupService.SetLaunchAtStartup(false, disableBackend));
        Assert.Equal(0, disableBackend.DeleteTaskCalls);
        Assert.Equal(1, disableBackend.DeleteRunCalls);

        var upgradeBackend = new FakeStartupBackend
        {
            Admin = true,
            RunRegistryValue = "\"D:\\Tools\\RemoteBuddy\\RemoteBuddy.App.exe\" --minimized",
            ScheduledTask = thirdPartyTask
        };
        Assert.False(StartupService.TryUpgradeStartupToElevatedIfNeeded(upgradeBackend));
        Assert.Equal(0, upgradeBackend.RegisterTaskCalls);
        Assert.Equal(0, upgradeBackend.DeleteRunCalls);
    }

    [Fact]
    public void IsLaunchAtStartupEnabled_RequiresMatchingExecutablePathAndEnabledTask()
    {
        var movedExeBackend = new FakeStartupBackend
        {
            CurrentExe = @"D:\Tools\RemoteBuddyNew\RemoteBuddy.App.exe",
            ScheduledTask = new ScheduledTaskInfo(true, true, @"D:\Tools\RemoteBuddyOld\RemoteBuddy.App.exe", "--minimized", true, SampleSid)
        };
        Assert.False(StartupService.IsLaunchAtStartupEnabled(movedExeBackend));

        var disabledTaskBackend = new FakeStartupBackend
        {
            ScheduledTask = new ScheduledTaskInfo(true, false, @"D:\Tools\RemoteBuddy\RemoteBuddy.App.exe", "--minimized", true, SampleSid)
        };
        Assert.False(StartupService.IsLaunchAtStartupEnabled(disabledTaskBackend));
    }

    [Fact]
    public void TryUpgradeStartupToElevatedIfNeeded_SilentlyMigratesMatchingRunEntryWhenAdmin()
    {
        var backend = new FakeStartupBackend
        {
            Admin = true,
            RunRegistryValue = "\"D:\\Tools\\RemoteBuddy\\RemoteBuddy.App.exe\" --minimized"
        };

        Assert.True(StartupService.TryUpgradeStartupToElevatedIfNeeded(backend));
        Assert.Equal(1, backend.RegisterTaskCalls);
        Assert.Equal(1, backend.DeleteRunCalls);
        Assert.Null(backend.RunRegistryValue);
        Assert.True(backend.ScheduledTask.Exists);
        Assert.True(backend.ScheduledTask.RunsElevated);
    }

    [Fact]
    public void TryUpgradeStartupToElevatedIfNeeded_SkipsNonAdminDifferentPathOrMissingStartup()
    {
        var nonAdmin = new FakeStartupBackend
        {
            Admin = false,
            RunRegistryValue = "\"D:\\Tools\\RemoteBuddy\\RemoteBuddy.App.exe\" --minimized"
        };
        Assert.False(StartupService.TryUpgradeStartupToElevatedIfNeeded(nonAdmin));
        Assert.Equal(0, nonAdmin.RegisterTaskCalls);
        Assert.NotNull(nonAdmin.RunRegistryValue);

        var otherExe = new FakeStartupBackend
        {
            Admin = true,
            RunRegistryValue = "\"C:\\Other\\RemoteBuddy.App.exe\" --minimized"
        };
        Assert.False(StartupService.TryUpgradeStartupToElevatedIfNeeded(otherExe));
        Assert.Equal(0, otherExe.RegisterTaskCalls);
        Assert.NotNull(otherExe.RunRegistryValue);

        var notEnabled = new FakeStartupBackend { Admin = true };
        Assert.False(StartupService.TryUpgradeStartupToElevatedIfNeeded(notEnabled));
        Assert.Equal(0, notEnabled.RegisterTaskCalls);
    }

    [Fact]
    public void TryUpgradeStartupToElevatedIfNeeded_PreservesRunKeyOnFailureAndDeduplicatesWhenAlreadyUpgraded()
    {
        var failingUpgrade = new FakeStartupBackend
        {
            Admin = true,
            RegisterTaskSucceeds = false,
            RunRegistryValue = "\"D:\\Tools\\RemoteBuddy\\RemoteBuddy.App.exe\" --minimized"
        };
        Assert.False(StartupService.TryUpgradeStartupToElevatedIfNeeded(failingUpgrade));
        Assert.Equal(0, failingUpgrade.DeleteRunCalls);
        Assert.NotNull(failingUpgrade.RunRegistryValue);

        var duplicateEntry = new FakeStartupBackend
        {
            Admin = true,
            RunRegistryValue = "\"D:\\Tools\\RemoteBuddy\\RemoteBuddy.App.exe\" --minimized",
            ScheduledTask = new ScheduledTaskInfo(true, true, @"D:\Tools\RemoteBuddy\RemoteBuddy.App.exe", "--minimized", true, SampleSid)
        };
        Assert.False(StartupService.TryUpgradeStartupToElevatedIfNeeded(duplicateEntry));
        Assert.Equal(0, duplicateEntry.RegisterTaskCalls);
        Assert.Equal(1, duplicateEntry.DeleteRunCalls);
        Assert.Null(duplicateEntry.RunRegistryValue);
    }

    [Fact]
    public void SingleInstanceIpc_MutexContentionAcrossThreadsAndShowWindowEventWorkWithCurrentUserAcl()
    {
        string suffix = Guid.NewGuid().ToString("N");
        string mutexName = $@"Local\RemoteBuddy.Test.Mutex.{suffix}";
        string eventName = $@"Local\RemoteBuddy.Test.Event.{suffix}";

        Assert.True(SingleInstanceIpc.TryAcquireInstanceMutex(mutexName, TimeSpan.Zero, out var firstMutex));
        Assert.NotNull(firstMutex);
        try
        {
            // Win32 Mutexes are re-entrant on the owning thread; verify contention from a different thread.
            bool? competingAcquired = null;
            Exception? threadEx = null;
            var competingThread = new Thread(() =>
            {
                try
                {
                    bool acquired = SingleInstanceIpc.TryAcquireInstanceMutex(mutexName, TimeSpan.Zero, out var secondMutex);
                    competingAcquired = acquired;
                    secondMutex?.Dispose();
                }
                catch (Exception ex)
                {
                    threadEx = ex;
                }
            });
            competingThread.Start();
            competingThread.Join();

            if (threadEx != null) throw threadEx;
            Assert.False(competingAcquired);

            using var showEvent = SingleInstanceIpc.CreateShowWindowEvent(eventName);
            Assert.True(SingleInstanceIpc.TrySignalShowWindowEvent(eventName));
            Assert.True(showEvent.WaitOne(TimeSpan.FromSeconds(1)));
        }
        finally
        {
            firstMutex!.ReleaseMutex();
            firstMutex.Dispose();
        }

        Assert.True(SingleInstanceIpc.TryAcquireInstanceMutex(mutexName, TimeSpan.Zero, out var reacquired));
        Assert.NotNull(reacquired);
        reacquired!.ReleaseMutex();
        reacquired.Dispose();
    }
}
