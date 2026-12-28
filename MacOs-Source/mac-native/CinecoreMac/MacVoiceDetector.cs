using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using CinecorePlayer2025.Audio;

namespace CinecoreMac;

/// <summary>
/// [NOI, 2026-11-26] Voce nei brani per l'Automix con il classificatore di suoni di macOS (SoundAnalysis, modello
/// addestrato da Apple: canto, coro, rap, parlato) tramite il programma a parte cinecore-voice (mac-native/VoiceDetect,
/// compilato da build-native-app.sh). Campioni su file temporaneo, avvio con ProcessLauncher (niente fork dell'app
/// durante la musica). Senza il programma l'Automix usa testo sincronizzato o stima dal suono.
/// </summary>
internal static class MacVoiceDetector
{
    private static readonly string? Exe = FindExe();

    private static string? FindExe()
    {
        foreach (var path in new[] { Environment.GetEnvironmentVariable("CINECORE_VOICE"), Path.Combine(AppContext.BaseDirectory, "cinecore-voice") })
            if (!string.IsNullOrEmpty(path) && File.Exists(path)) return path;
        return null;
    }

    public static void Install()
    {
        if (Exe != null) AutomixAnalyzer.ExternalVoice = Run;
    }

    /// <summary>
    /// Punteggio del modello (0-100) -> probabilita' per il planner: 25 vale 0,5 (la sua soglia), 40 e oltre e' voce
    /// certa. Sui 15 strumentali del banco il massimo e' 21 (0,37), sul canto 40-70.
    /// </summary>
    private static byte ToProbability(int score) => (byte)Math.Clamp((int)Math.Round((score - 10) * 100 / 30.0), 0, 100);

    private static byte[]? Run(float[] samples, int rate)
    {
        string file = Path.Combine(Path.GetTempPath(), $"cinecore-voice-{Environment.ProcessId}-{Guid.NewGuid():N}.f32");
        try
        {
            using (var stream = File.Create(file)) stream.Write(MemoryMarshal.AsBytes(samples.AsSpan()));
            var (exit, stdout, stderr) = ProcessLauncher.Run(Exe!, new[] { file, rate.ToString(CultureInfo.InvariantCulture) }, true, 60000, CancellationToken.None);
            if (exit != 0) { Console.Error.WriteLine("voce: " + stderr.Trim()); return null; }
            var seconds = new List<byte>();
            foreach (var line in System.Text.Encoding.UTF8.GetString(stdout).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var parts = line.Split(' ');
                if (parts.Length >= 2 && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int score)) seconds.Add(ToProbability(score));
            }
            return seconds.Count > 0 ? seconds.ToArray() : null;
        }
        catch (Exception ex) { Console.Error.WriteLine("voce: " + ex.Message); return null; }
        finally { try { File.Delete(file); } catch { } }
    }
}
