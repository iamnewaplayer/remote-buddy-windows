// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Bluetooth;
using Xunit;

namespace RemoteBuddy.Tests;

public class BluetoothCapabilitiesRetryPolicyTests
{
    [Fact]
    public void RetrySchedule_MatchesBoundedBackoffDefaults()
    {
        Assert.Equal([600, 1200, 2400], BluetoothCapabilitiesRetryPolicy.RetryDelaysMilliseconds);
        Assert.Equal(5000, BluetoothCapabilitiesRetryPolicy.TotalTimeoutMilliseconds);
        Assert.Equal(600, BluetoothCapabilitiesRetryPolicy.GetNextRetryDelayMilliseconds(0));
        Assert.Equal(1200, BluetoothCapabilitiesRetryPolicy.GetNextRetryDelayMilliseconds(1));
        Assert.Equal(2400, BluetoothCapabilitiesRetryPolicy.GetNextRetryDelayMilliseconds(2));
        Assert.Null(BluetoothCapabilitiesRetryPolicy.GetNextRetryDelayMilliseconds(3));
        Assert.Null(BluetoothCapabilitiesRetryPolicy.GetNextRetryDelayMilliseconds(-1));
    }

    [Fact]
    public async Task NegotiateAsync_CompletesImmediatelyWithoutRetries()
    {
        int writes = 0;
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);

        var outcome = await BluetoothCapabilitiesRetryPolicy.NegotiateAsync(
            writeGetCapabilitiesAsync: _ =>
            {
                writes++;
                tcs.TrySetResult("caps_v1");
                return Task.FromResult(true);
            },
            capabilitiesTask: tcs.Task,
            retryDelaysMs: [50, 100, 200],
            totalTimeoutMs: 1000);

        Assert.True(outcome.InitialWriteSucceeded);
        Assert.Equal(0, outcome.RetryAttemptsSent);
        Assert.Equal(1, writes);
        Assert.Equal("caps_v1", outcome.Capabilities);
    }

    [Fact]
    public async Task NegotiateAsync_RetriesInPlaceAndSucceedsOnSecondAttempt()
    {
        int writes = 0;
        var retryCallbacks = new List<(int Attempt, bool Ok)>();
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);

        var outcome = await BluetoothCapabilitiesRetryPolicy.NegotiateAsync(
            writeGetCapabilitiesAsync: _ =>
            {
                writes++;
                if (writes == 2)
                {
                    tcs.TrySetResult("caps_after_retry");
                }
                return Task.FromResult(true);
            },
            capabilitiesTask: tcs.Task,
            retryDelaysMs: [20, 40, 80],
            totalTimeoutMs: 1000,
            onRetryAttempt: (attempt, ok) => retryCallbacks.Add((attempt, ok)));

        Assert.True(outcome.InitialWriteSucceeded);
        Assert.Equal(1, outcome.RetryAttemptsSent);
        Assert.Equal(2, writes);
        Assert.Equal("caps_after_retry", outcome.Capabilities);
        Assert.Single(retryCallbacks);
        Assert.Equal((1, true), retryCallbacks[0]);
    }

    [Fact]
    public async Task NegotiateAsync_InitialWriteFailureShortCircuitsWithoutRetries()
    {
        int writes = 0;
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);

        var outcome = await BluetoothCapabilitiesRetryPolicy.NegotiateAsync(
            writeGetCapabilitiesAsync: _ =>
            {
                writes++;
                return Task.FromResult(false);
            },
            capabilitiesTask: tcs.Task,
            retryDelaysMs: [20, 40],
            totalTimeoutMs: 500);

        Assert.False(outcome.InitialWriteSucceeded);
        Assert.Equal(0, outcome.RetryAttemptsSent);
        Assert.Equal(1, writes);
        Assert.Null(outcome.Capabilities);
    }

    [Fact]
    public async Task NegotiateAsync_BoundsRetriesByOverallTimeout()
    {
        int writes = 0;
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);

        var outcome = await BluetoothCapabilitiesRetryPolicy.NegotiateAsync(
            writeGetCapabilitiesAsync: _ =>
            {
                writes++;
                return Task.FromResult(true);
            },
            capabilitiesTask: tcs.Task,
            retryDelaysMs: [20, 20, 500],
            totalTimeoutMs: 120);

        Assert.True(outcome.InitialWriteSucceeded);
        Assert.Equal(2, outcome.RetryAttemptsSent);
        Assert.Equal(3, writes);
        Assert.Null(outcome.Capabilities);
    }

    [Fact]
    public async Task NegotiateAsync_CanceledOrFaultedCapabilitiesTask_ReturnsNullWithoutThrowing()
    {
        var canceledTcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        canceledTcs.SetCanceled();

        var canceledOutcome = await BluetoothCapabilitiesRetryPolicy.NegotiateAsync(
            writeGetCapabilitiesAsync: _ => Task.FromResult(true),
            capabilitiesTask: canceledTcs.Task,
            retryDelaysMs: [20, 40],
            totalTimeoutMs: 500);

        Assert.True(canceledOutcome.InitialWriteSucceeded);
        Assert.Equal(0, canceledOutcome.RetryAttemptsSent);
        Assert.Null(canceledOutcome.Capabilities);

        var faultedTcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        faultedTcs.SetException(new InvalidOperationException("simulated capabilities fault"));

        var faultedOutcome = await BluetoothCapabilitiesRetryPolicy.NegotiateAsync(
            writeGetCapabilitiesAsync: _ => Task.FromResult(true),
            capabilitiesTask: faultedTcs.Task,
            retryDelaysMs: [20, 40],
            totalTimeoutMs: 500);

        Assert.True(faultedOutcome.InitialWriteSucceeded);
        Assert.Equal(0, faultedOutcome.RetryAttemptsSent);
        Assert.Null(faultedOutcome.Capabilities);
    }
}
