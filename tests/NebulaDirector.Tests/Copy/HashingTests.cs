// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO.Hashing;
using NebulaDirector.Core.Hashing;

namespace NebulaDirector.Tests.Copy;

public class HashingTests
{
    private static string Expected(byte[] data) => Convert.ToHexString(XxHash128.Hash(data)).ToLowerInvariant();

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(511)]
    [InlineData(4096)]
    [InlineData(4097)]
    [InlineData(5 * 1024 * 1024 + 13)]
    public void HashFile_sin_cache_coincide_con_XxHash128_del_contenido(int size)
    {
        using var t = new TempTree();
        var data = new byte[size];
        new Random(size).NextBytes(data);
        var p = t.WriteSrcBytes("a.bin", data);
        Assert.Equal(Expected(data), FileHasher.HashFile(p));
    }

    [Fact]
    public void HashFile_lee_un_stream_ADS()
    {
        using var t = new TempTree();
        var p = t.WriteSrc("a.txt", "principal");
        var ads = new byte[10_000];
        new Random(7).NextBytes(ads);
        File.WriteAllBytes(p + ":secreto", ads);
        Assert.Equal(Expected(ads), FileHasher.HashFile(p, "secreto"));
        Assert.Equal(Expected(ads), FileHasher.HashFile(p + ":secreto"));
        Assert.Equal(Expected("principal"u8.ToArray()), FileHasher.HashFile(p));
    }

    [Fact]
    public void Tamano_de_sector_es_potencia_de_dos_razonable()
    {
        int s = FileHasher.GetSectorSize(TempTree.Base);
        Assert.Contains(s, new[] { 512, 1024, 2048, 4096, 8192, 16384, 32768, 65536 });
    }

    [Fact]
    public void HashBytes_coincide()
    {
        var d = new byte[] { 1, 2, 3, 4 };
        Assert.Equal(Expected(d), FileHasher.HashBytes(d));
    }
}
