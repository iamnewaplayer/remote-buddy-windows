// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.Remotes;

public readonly record struct RemoteHidDecodeResult(
    bool Recognized,
    List<RemoteButton> Buttons,
    bool VoiceHoldPressed = false);

public enum RemoteEtwStrategy
{
    GoogleG9N9N = 0,
    Xiaomi = 1,
    T1Remote = 2,
    GoogleGY3LE = 3,
    GoogleZTKAIR57 = 4
}
