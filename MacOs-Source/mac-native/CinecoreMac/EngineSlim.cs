using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace CinecoreMac;

/// <summary>
/// Le DLL che wineboot copia nel prefisso (system32) diventano collegamenti fissi a quelle di Wine quando sono identiche:
/// un file solo sul disco. La dieta di Wine si fa quando si prepara il pacchetto (mac/build-wine-slim.py).
/// </summary>
internal static class EngineSlim
{
    /// <summary>
    /// Le DLL del prefisso identiche a quelle di Wine diventano collegamenti fissi (stesso file sul disco).
    /// system32 = aarch64-windows. Restituisce i byte risparmiati.
    /// </summary>
    public static long LinkPrefixDlls(string wineApp, string prefix)
    {
        long saved = 0;
        string lib = Path.Combine(wineApp, "Contents", "lib", "wine");
        foreach (var (win, wine) in new[] { ("system32", "aarch64-windows") })
        {
            string winDir = Path.Combine(prefix, "drive_c", "windows", win), wineDir = Path.Combine(lib, wine);
            if (!Directory.Exists(winDir) || !Directory.Exists(wineDir)) continue;
            var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string f in Directory.EnumerateFiles(wineDir)) byName[Path.GetFileName(f)] = f;
            foreach (string target in Directory.EnumerateFiles(winDir, "*", SearchOption.AllDirectories))
            {
                // Anche system32/drivers/*.sys: in Wine stanno tutti nella stessa cartella. Si collega solo se identico.
                if (!byName.TryGetValue(Path.GetFileName(target), out string? source)) continue;
                var ti = new FileInfo(target); var si = new FileInfo(source);
                if (ti.LinkTarget != null || si.LinkTarget != null || ti.Length != si.Length || ti.Length == 0) continue;
                if (SameInode(target, source) || !SameContent(target, source)) continue;
                string tmp = target + ".cinecore-link";
                if (link(source, tmp) != 0) continue;
                File.Move(tmp, target, overwrite: true);
                saved += ti.Length;
            }
        }
        return saved;
    }

    private static bool SameContent(string a, string b)
    {
        using var fa = File.OpenRead(a); using var fb = File.OpenRead(b);
        return SHA256.HashData(fa).AsSpan().SequenceEqual(SHA256.HashData(fb));
    }

    private static bool SameInode(string a, string b) =>
        stat(a, out var sa) == 0 && stat(b, out var sb) == 0 && sa.Dev == sb.Dev && sa.Ino == sb.Ino;

    private static long DirSize(string dir)
    {
        long size = 0;
        foreach (string f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            try { var fi = new FileInfo(f); if (fi.LinkTarget == null) size += fi.Length; } catch (IOException) { }
        return size;
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int link(string existing, string newPath);

    // struct stat di macOS (64 bit): st_dev int32, st_mode uint16, st_nlink uint16, st_ino uint64, ...
    [StructLayout(LayoutKind.Sequential)]
    private struct StatBuf
    {
        public int Dev; public ushort Mode; public ushort Nlink; public ulong Ino;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)] public byte[] Rest;
    }

    [DllImport("libc", EntryPoint = "stat", SetLastError = true)]
    private static extern int stat(string path, out StatBuf buf);
}
