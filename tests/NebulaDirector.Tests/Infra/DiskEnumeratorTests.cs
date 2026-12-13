// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Disks;

namespace NebulaDirector.Tests.Infra;

public class DiskEnumeratorTests
{
    [Fact]
    public void Lista_discos_y_el_de_arranque_tiene_IsBoot()
    {
        System.Collections.Generic.IReadOnlyList<NebulaDirector.Core.Contracts.DiskInfo> disks;
        try { disks = new DiskEnumerator().GetDisks(); }
        catch (Exception ex) when (ex is System.Management.ManagementException or UnauthorizedAccessException)
        {
            Console.WriteLine("WMI de Storage no disponible sin admin: " + ex.Message);
            return; // xUnit 2.9 no tiene Skip dinámico: se registra el motivo y se sale
        }
        Assert.NotEmpty(disks);
        Assert.Contains(disks, d => d.IsBoot);
        Assert.All(disks, d => { Assert.True(d.SizeBytes > 0); Assert.True(d.LogicalSectorSize >= 512); });
    }

    [Fact]
    public void GetDiskNumberForPath_del_directorio_de_Windows_es_el_disco_de_arranque()
    {
        var en = new DiskEnumerator();
        System.Collections.Generic.IReadOnlyList<NebulaDirector.Core.Contracts.DiskInfo> disks;
        int n;
        try { disks = en.GetDisks(); n = en.GetDiskNumberForPath(Environment.GetFolderPath(Environment.SpecialFolder.Windows)); }
        catch (Exception ex) when (ex is System.Management.ManagementException or UnauthorizedAccessException or IOException)
        {
            Console.WriteLine("No disponible sin admin: " + ex.Message);
            return;
        }
        Assert.Contains(disks, d => d.Number == n && d.IsBoot);
    }
}
