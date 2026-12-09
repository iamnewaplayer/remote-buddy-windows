// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

namespace RemoteBuddy.Core.Bluetooth;

/// <summary>
/// Bounded in-place retry schedule for ATVV <c>GET_CAPS</c> negotiation so a single dropped
/// command during a post-wake GATT race does not tear down the whole connection.
/// </summary>
public static class BluetoothCapabilitiesRetryPolicy
{
    /// <summary>
    /// Relative delays (milliseconds) between in-place <c>GET_CAPS</c> retries after the
    /// initial write (+600 ms, +1800 ms, +4200 ms).
    /// </summary>
    public static readonly int[] RetryDelaysMilliseconds = [600, 1200, 2400];

    public const int TotalTimeoutMilliseconds = 5000;

    public static int? GetNextRetryDelayMilliseconds(int retryIndex)
    {
        if (retryIndex < 0 || retryIndex >= RetryDelaysMilliseconds.Length)
            return null;
        return RetryDelaysMilliseconds[retryIndex];
    }

    public readonly record struct NegotiationOutcome<TCapabilities>(
        TCapabilities? Capabilities,
        bool InitialWriteSucceeded,
        int RetryAttemptsSent);

    /// <summary>
    /// Runs ATVV <c>GET_CAPS</c> negotiation with bounded in-place retries until
    /// <paramref name="capabilitiesTask"/> completes or the overall timeout elapses.
    /// </summary>
    public static async Task<NegotiationOutcome<TCapabilities>> NegotiateAsync<TCapabilities>(
        Func<CancellationToken, Task<bool>> writeGetCapabilitiesAsync,
        Task<TCapabilities?> capabilitiesTask,
        int[]? retryDelaysMs = null,
        int totalTimeoutMs = TotalTimeoutMilliseconds,
        Action<int, bool>? onRetryAttempt = null,
        CancellationToken cancellationToken = default)
        where TCapabilities : class
    {
        ArgumentNullException.ThrowIfNull(writeGetCapabilitiesAsync);
        ArgumentNullException.ThrowIfNull(capabilitiesTask);

        var delays = retryDelaysMs ?? RetryDelaysMilliseconds;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(totalTimeoutMs);
        var token = timeoutCts.Token;

        bool initialOk = await writeGetCapabilitiesAsync(token).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (!initialOk)
        {
            return new NegotiationOutcome<TCapabilities>(null, InitialWriteSucceeded: false, RetryAttemptsSent: 0);
        }

        int retriesSent = 0;
        for (int i = 0; i < delays.Length; i++)
        {
            if (capabilitiesTask.IsCompleted)
            {
                return new NegotiationOutcome<TCapabilities>(
                    await TryGetCapabilitiesAsync(capabilitiesTask, cancellationToken).ConfigureAwait(false),
                    true,
                    retriesSent);
            }

            try
            {
                var winner = await Task.WhenAny(capabilitiesTask, Task.Delay(delays[i], token)).ConfigureAwait(false);
                if (winner == capabilitiesTask)
                {
                    return new NegotiationOutcome<TCapabilities>(
                        await TryGetCapabilitiesAsync(capabilitiesTask, cancellationToken).ConfigureAwait(false),
                        true,
                        retriesSent);
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                break;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (token.IsCancellationRequested || capabilitiesTask.IsCompleted)
            {
                break;
            }

            retriesSent++;
            bool retryOk;
            try
            {
                retryOk = await writeGetCapabilitiesAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                break;
            }
            onRetryAttempt?.Invoke(retriesSent, retryOk);
        }

        if (capabilitiesTask.IsCompleted)
        {
            return new NegotiationOutcome<TCapabilities>(
                await TryGetCapabilitiesAsync(capabilitiesTask, cancellationToken).ConfigureAwait(false),
                true,
                retriesSent);
        }

        try
        {
            var finalWinner = await Task.WhenAny(capabilitiesTask, Task.Delay(Timeout.Infinite, token)).ConfigureAwait(false);
            if (finalWinner == capabilitiesTask)
            {
                return new NegotiationOutcome<TCapabilities>(
                    await TryGetCapabilitiesAsync(capabilitiesTask, cancellationToken).ConfigureAwait(false),
                    true,
                    retriesSent);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Overall timeout elapsed.
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new NegotiationOutcome<TCapabilities>(
            capabilitiesTask.IsCompleted
                ? await TryGetCapabilitiesAsync(capabilitiesTask, cancellationToken).ConfigureAwait(false)
                : null,
            InitialWriteSucceeded: true,
            RetryAttemptsSent: retriesSent);
    }

    private static async Task<TCapabilities?> TryGetCapabilitiesAsync<TCapabilities>(
        Task<TCapabilities?> capabilitiesTask,
        CancellationToken callerToken)
        where TCapabilities : class
    {
        try
        {
            return await capabilitiesTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!callerToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception) when (!callerToken.IsCancellationRequested)
        {
            return null;
        }
    }
}
