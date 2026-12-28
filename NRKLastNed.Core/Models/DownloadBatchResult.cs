using System;

namespace NRKLastNed.Core.Models
{
    /// <summary>
    /// Resultatet når en nedlastingskø er ferdig, avbrutt eller delvis feilet.
    /// </summary>
    public class DownloadBatchResult : EventArgs
    {
        public int TotalCount { get; init; }
        public int FailedCount { get; init; }
        public bool IsCancelled { get; init; }
    }
}
