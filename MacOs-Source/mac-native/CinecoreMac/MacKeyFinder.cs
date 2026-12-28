using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using CinecorePlayer2025.Audio;

namespace CinecoreMac;

/// <summary>
/// [NOI, 2026-11-25] Tonalita' dei brani con libKeyFinder (il rilevatore di Mixxx, GPL-3.0-or-later) tramite il
/// programma a parte cinecore-keyfinder (mac-native/KeyFinder, compilato da build-native-app.sh). I campioni passano da
/// un file temporaneo; il programma lo avvia ProcessLauncher (niente fork dell'app durante la musica). Senza il
/// programma KeyDetector usa il suo rilevatore interno.
/// </summary>
internal static class MacKeyFinder
{
    private static readonly string? Exe = FindExe();

    private static string? FindExe()
    {
        foreach (var path in new[] { Environment.GetEnvironmentVariable("CINECORE_KEYFINDER"), Path.Combine(AppContext.BaseDirectory, "cinecore-keyfinder") })
            if (!string.IsNullOrEmpty(path) && File.Exists(path)) return path;
        return null;
    }

    public static void Install()
    {
        if (Exe != null) KeyDetector.External = Run;
    }

    private static (int Key, int[] Segments)? Run(float[] samples, int rate)
    {
        string file = Path.Combine(Path.GetTempPath(), $"cinecore-key-{Environment.ProcessId}-{Guid.NewGuid():N}.f32");
        try
        {
            using (var stream = File.Create(file)) stream.Write(MemoryMarshal.AsBytes(samples.AsSpan()));
            var (exit, stdout, stderr) = ProcessLauncher.Run(Exe!, new[] { file, rate.ToString(System.Globalization.CultureInfo.InvariantCulture), "15" },
                true, 60000, CancellationToken.None);
            if (exit != 0) { Console.Error.WriteLine("keyfinder: " + stderr.Trim()); return null; }
            int key = -2; var segments = new List<int>();
            foreach (var line in System.Text.Encoding.UTF8.GetString(stdout).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var parts = line.Split(' ');
                if (parts.Length != 2 || !int.TryParse(parts[1], out int value)) continue;
                if (parts[0] == "key") key = value; else if (parts[0] == "seg") segments.Add(value);
            }
            return key == -2 ? null : (key, segments.ToArray());
        }
        catch (Exception ex) { Console.Error.WriteLine("keyfinder: " + ex.Message); return null; }
        finally { try { File.Delete(file); } catch { } }
    }
}
