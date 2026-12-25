using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RonPresence;

/// <summary>Lecture seule de la mémoire du jeu. Rien n'est jamais écrit ni injecté dans le processus.</summary>
internal sealed unsafe class GameMemory : IDisposable
{
    private const uint ProcessVmRead = 0x0010;
    private const uint ProcessQueryLimitedInformation = 0x1000;

    private readonly SafeProcessHandle _handle;

    public GameMemory(Process process)
    {
        _handle = OpenProcess(ProcessVmRead | ProcessQueryLimitedInformation, false, process.Id);
        if (_handle.IsInvalid)
            throw new InvalidOperationException($"Accès au jeu refusé (erreur Windows {Marshal.GetLastWin32Error()}).");

        ImageBase = process.MainModule?.BaseAddress
            ?? throw new InvalidOperationException("Module principal du jeu introuvable.");
    }

    public nint ImageBase { get; }

    public static bool IsPointer(nint value) => (long)value is > 0x10000 and < 0x7FFF_FFFF_FFFF;

    public bool TryRead(nint address, Span<byte> buffer)
    {
        if (!IsPointer(address)) return false;
        fixed (byte* target = buffer)
            return ReadProcessMemory(_handle, address, target, (nuint)buffer.Length, out var read) && read == (nuint)buffer.Length;
    }

    /// <summary>Valeur lue, ou la valeur par défaut si l'adresse n'est plus valide.</summary>
    public T Read<T>(nint address) where T : unmanaged
    {
        T value = default;
        return TryRead(address, new Span<byte>(&value, Unsafe.SizeOf<T>())) ? value : default;
    }

    public nint Pointer(nint address)
    {
        var value = Read<nint>(address);
        return IsPointer(value) ? value : 0;
    }

    /// <summary>Lit une grande zone bloc par bloc ; les blocs illisibles restent à zéro.</summary>
    public byte[] ReadBlock(nint address, int length)
    {
        const int step = 1 << 16;
        var data = new byte[length];
        for (var offset = 0; offset < length; offset += step)
            TryRead(address + offset, data.AsSpan(offset, Math.Min(step, length - offset)));
        return data;
    }

    /// <summary>Adresse et taille d'une section de l'exécutable (par exemple « .data »).</summary>
    public (nint Address, int Size) Section(string name)
    {
        var header = ReadBlock(ImageBase, 0x1000);
        var pe = BitConverter.ToInt32(header, 0x3C);
        var count = BitConverter.ToUInt16(header, pe + 6);
        var first = pe + 24 + BitConverter.ToUInt16(header, pe + 20);
        for (var i = 0; i < count; i++)
        {
            var entry = first + i * 40;
            if (System.Text.Encoding.ASCII.GetString(header, entry, 8).TrimEnd('\0') == name)
                return (ImageBase + BitConverter.ToInt32(header, entry + 12), BitConverter.ToInt32(header, entry + 8));
        }
        throw new InvalidOperationException($"Section {name} introuvable.");
    }

    public void Dispose() => _handle.Dispose();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadProcessMemory(SafeProcessHandle process, nint address, byte* buffer, nuint size, out nuint read);
}
