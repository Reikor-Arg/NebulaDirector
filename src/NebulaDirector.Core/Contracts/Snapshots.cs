// SPDX-License-Identifier: GPL-3.0-or-later
namespace NebulaDirector.Core.Contracts;

public interface ISnapshot : IDisposable      // Dispose borra la instantánea
{
    string OriginalVolume { get; }            // "D:\"
    string DeviceObject { get; }              // "\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopyN"
    string MapPath(string originalPath);      // "D:\x\y" -> "\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopyN\x\y"
}

public interface ISnapshotProvider
{
    ISnapshot Create(string volumeRoot);
}
