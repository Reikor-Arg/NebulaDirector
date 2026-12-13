// SPDX-License-Identifier: GPL-3.0-or-later
namespace NebulaDirector.Core.Contracts;

public sealed record ProgressInfo(string Phase, string? CurrentItem, long BytesDone, long BytesTotal,
                                  long ItemsDone, long ItemsTotal, double BytesPerSecond);

public enum LogLevel { Info, Warning, Error }

public interface IProgressSink
{
    void Report(ProgressInfo p);
    void Log(LogLevel level, string message);
}
