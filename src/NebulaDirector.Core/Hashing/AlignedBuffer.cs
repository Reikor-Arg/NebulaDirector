// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;

namespace NebulaDirector.Core.Hashing;

/// <summary>Buffer de memoria nativa alineado (para lecturas FILE_FLAG_NO_BUFFERING).</summary>
public sealed unsafe class AlignedBuffer : IDisposable
{
    private void* _ptr;

    public int Length { get; }
    public int Alignment { get; }

    public AlignedBuffer(int length, int alignment)
    {
        if (alignment <= 0 || (alignment & (alignment - 1)) != 0) throw new ArgumentException("La alineación debe ser potencia de 2.", nameof(alignment));
        if (length <= 0 || length % alignment != 0) throw new ArgumentException("El largo debe ser múltiplo de la alineación.", nameof(length));
        Length = length;
        Alignment = alignment;
        _ptr = NativeMemory.AlignedAlloc((nuint)length, (nuint)alignment);
    }

    public Span<byte> Span => new(_ptr, Length);

    public void Dispose()
    {
        if (_ptr != null) { NativeMemory.AlignedFree(_ptr); _ptr = null; }
    }

    ~AlignedBuffer() => Dispose();
}
