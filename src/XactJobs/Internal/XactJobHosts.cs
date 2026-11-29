// Copyright (c) 2025 XactJobs
// Licensed under the MIT License. See LICENSE in the repository root.

namespace XactJobs.Internal
{
    /// <summary>
    /// The hosts a job may run on (<see cref="XactJobBase.HostsAllowed"/>) or not (<see cref="XactJobBase.HostsForbidden"/>), and the
    /// host id of this process's workers. A list is stored as <c>;host-a;host-b;</c>: with the separator at both ends, the claims find a
    /// whole name by searching for <c>;name;</c> (<see cref="Key"/>), with the database's plain position function (no wildcards, no regex).
    /// </summary>
    internal static class XactJobHosts
    {
        /// <summary>The longest stored list (Oracle's NVARCHAR2 holds 2000 characters).</summary>
        public const int MaxListLength = 2000;

        private const char Separator = ';';

        /// <summary>
        /// The host id of this process: the configured one, or else the machine name. Lowercase, as the stored lists are.
        /// </summary>
        public static string ResolveHostId(string? configuredHostId)
        {
            return Normalize(configuredHostId ?? Environment.MachineName, nameof(XactJobsOptions<Microsoft.EntityFrameworkCore.DbContext>.HostId));
        }

        /// <summary>
        /// What the claims search the lists for: the host id (from <see cref="ResolveHostId"/>) between separators. Null: this machine's.
        /// </summary>
        public static string Key(string? hostId) => $"{Separator}{hostId ?? ResolveHostId(null)}{Separator}";

        /// <summary>
        /// The stored list of the hosts: normalized, without duplicates, ordered, between separators.
        /// </summary>
        public static string ToList(IEnumerable<string> hostIds, string paramName)
        {
            ArgumentNullException.ThrowIfNull(hostIds, paramName);

            var normalized = hostIds.Select(h => Normalize(h, paramName))
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToList();

            if (normalized.Count == 0)
            {
                throw new ArgumentException("The list of hosts is empty.", paramName);
            }

            var list = $"{Separator}{string.Join(Separator, normalized)}{Separator}";

            if (list.Length > MaxListLength)
            {
                throw new ArgumentException($"The list of hosts is {list.Length} characters long, more than the {MaxListLength} it can have.", paramName);
            }

            return list;
        }

        /// <summary>The host ids of a stored list, for display. Empty for null.</summary>
        public static IReadOnlyList<string> Parse(string? list)
        {
            return list == null ? [] : list.Split(Separator, StringSplitOptions.RemoveEmptyEntries);
        }

        /// <summary>
        /// Trimmed and lowercase (machine names are uppercase on Windows, and PostgreSQL and Oracle compare case). It can't be empty,
        /// nor contain the separator.
        /// </summary>
        private static string Normalize(string? hostId, string paramName)
        {
            var normalized = hostId?.Trim().ToLowerInvariant();

            if (string.IsNullOrEmpty(normalized))
            {
                throw new ArgumentException("A host id can't be empty.", paramName);
            }

            if (normalized.Contains(Separator))
            {
                throw new ArgumentException($"The host id '{hostId}' contains '{Separator}', which separates the hosts of a list.", paramName);
            }

            if (normalized.Length + 2 > MaxListLength)
            {
                throw new ArgumentException($"The host id '{hostId}' is too long.", paramName);
            }

            return normalized;
        }
    }
}
