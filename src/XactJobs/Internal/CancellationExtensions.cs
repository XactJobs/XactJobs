// Copyright (c) 2025 XactJobs
// Licensed under the MIT License. See LICENSE in the repository root.

using Microsoft.Extensions.Logging;

namespace XactJobs.Internal
{
    /// <summary>
    /// A callback registered on a token shouldn't throw, but MySql.Data's does, if the token is cancelled during the TLS handshake of a
    /// new connection. .NET runs all the callbacks, then throws their exceptions to whoever cancelled the token: the shutdown, which must
    /// go on (e.g. clear the leases). So they're logged.
    /// </summary>
    internal static class CancellationExtensions
    {
        public static async Task CancelAndLogAsync(this CancellationTokenSource cts, ILogger logger)
        {
            try
            {
                await cts.CancelAsync()
                    .ConfigureAwait(false);
            }
            catch (AggregateException ex)
            {
                logger.LogThrowingCallback(ex);
            }
        }

        public static void LogThrowingCallback(this ILogger logger, AggregateException exception)
        {
            logger.LogWarning(exception, "A cancellation callback threw while stopping, e.g. the database provider's. The shutdown goes on");
        }
    }
}
