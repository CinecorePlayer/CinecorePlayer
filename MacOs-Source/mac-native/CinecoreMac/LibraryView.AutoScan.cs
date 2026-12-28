using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;

namespace CinecoreMac;

/// <summary>
/// [NOI, 2026-12-03] Controllo automatico delle cartelle della libreria: prima i file nuovi comparivano solo all'avvio
/// o con "Scansiona". Le cartelle sui dischi del Mac si osservano con FileSystemWatcher (FSEvents: nessun giro sul
/// disco finche' non cambia qualcosa); quando arriva, sparisce o si rinomina un file del tipo giusto si rilegge solo
/// quella categoria, dopo qualche secondo di calma (una copia lunga = una scansione sola). Una cartella nuova conta
/// solo se dentro ha file della categoria (le build e i download in Downloads non fanno rileggere la Musica).
/// Dischi di rete e rclone (FUSE): gli avvisi non arrivano, si ricontrollano ogni 15 minuti.
/// </summary>
internal sealed partial class LibraryView
{
    private readonly List<FileSystemWatcher> _watchers = new();
    private readonly Dictionary<string, HashSet<string>> _pendingDirs = new(StringComparer.Ordinal);
    private readonly HashSet<string> _pendingCategories = new(StringComparer.Ordinal);
    private readonly object _autoScanLock = new();
    private DispatcherTimer? _autoScanDebounce, _slowMountTimer;
    private bool _autoScanning;
    private const int AutoScanQuietMs = 4000;
    private static readonly TimeSpan SlowMountEvery = TimeSpan.FromMinutes(15);

    /// <summary>Rimette gli osservatori sulle cartelle attuali (all'apertura e dopo aver aggiunto o tolto cartelle).</summary>
    internal void RefreshFolderWatchers()
    {
        foreach (var w in _watchers) { try { w.EnableRaisingEvents = false; w.Dispose(); } catch { } }
        _watchers.Clear();
        if (Environment.GetEnvironmentVariable("CINECORE_NO_AUTOSCAN") == "1") return;
        foreach (string category in LibraryStore.FolderCategories)
            foreach (string root in LibraryStore.GetRoots(category))
            {
                if (MacStorage.IsSlowMount(root)) continue;
                try
                {
                    if (!Directory.Exists(root)) continue;
                    var w = new FileSystemWatcher(root) { IncludeSubdirectories = true, InternalBufferSize = 64 * 1024,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName };
                    string cat = category;
                    w.Created += (_, e) => OnFolderEvent(cat, e.FullPath, null);
                    w.Deleted += (_, e) => OnFolderEvent(cat, e.FullPath, null);
                    w.Renamed += (_, e) => OnFolderEvent(cat, e.FullPath, e.OldFullPath);
                    // Troppi avvisi insieme (copia di una cartella enorme): si rilegge la categoria e basta.
                    w.Error += (_, _) => { lock (_autoScanLock) _pendingCategories.Add(cat); Dispatcher.UIThread.Post(KickAutoScan); };
                    w.EnableRaisingEvents = true;
                    _watchers.Add(w);
                }
                catch (Exception ex) { Console.Error.WriteLine($"[libreria] controllo automatico non attivo su {root}: {ex.Message}"); }
            }
        _slowMountTimer ??= new DispatcherTimer(SlowMountEvery, DispatcherPriority.Background, (_, _) => _ = ScanSlowMountsAsync());
        _slowMountTimer.Start();
    }

    private void StopFolderWatchers()
    {
        foreach (var w in _watchers) { try { w.EnableRaisingEvents = false; w.Dispose(); } catch { } }
        _watchers.Clear();
        _slowMountTimer?.Stop();
        _autoScanDebounce?.Stop();
    }

    private static bool HiddenPart(string path) => path.Split('/').Any(part => part.StartsWith('.'));

    /// <summary>Thread dell'osservatore: decide in fretta se l'evento puo' riguardare la libreria.</summary>
    private void OnFolderEvent(string category, string path, string? oldPath)
    {
        if (HiddenPart(path)) return;
        bool relevant = LibraryStore.IsLibraryFile(path, category) || (oldPath != null && LibraryStore.IsLibraryFile(oldPath, category));
        lock (_autoScanLock)
        {
            if (relevant) _pendingCategories.Add(category);
            // Senza estensione puo' essere una cartella (nuova, spostata qui o rinominata): si guarda dentro dopo.
            else if (Path.GetExtension(path).Length == 0 || Directory.Exists(path))
            {
                if (!_pendingDirs.TryGetValue(category, out var dirs)) _pendingDirs[category] = dirs = new(StringComparer.Ordinal);
                dirs.Add(path);
                // Cartella tolta o rinominata: se nell'indice c'erano file li' sotto, va riletta.
                string prefix = (oldPath ?? path).TrimEnd('/') + "/";
                if (!Directory.Exists(path) || oldPath != null) dirs.Add("\u0000" + prefix);
            }
            else return;
        }
        Dispatcher.UIThread.Post(KickAutoScan);
    }

    private void KickAutoScan()
    {
        _autoScanDebounce ??= new DispatcherTimer(TimeSpan.FromMilliseconds(AutoScanQuietMs), DispatcherPriority.Background, (_, _) =>
        {
            _autoScanDebounce!.Stop();
            _ = RunAutoScanAsync();
        });
        // Ogni nuovo avviso sposta l'attesa: una copia in corso non fa partire una scansione per file.
        _autoScanDebounce.Stop();
        _autoScanDebounce.Start();
    }

    private async Task RunAutoScanAsync()
    {
        if (_autoScanning) { KickAutoScan(); return; }
        _autoScanning = true;
        try
        {
            HashSet<string> categories;
            Dictionary<string, HashSet<string>> dirs;
            lock (_autoScanLock)
            {
                categories = new(_pendingCategories, StringComparer.Ordinal);
                dirs = _pendingDirs.ToDictionary(kv => kv.Key, kv => kv.Value);
                _pendingCategories.Clear(); _pendingDirs.Clear();
            }
            // Cartelle: contano solo se hanno file della categoria (o se ne avevano, se sono sparite).
            await Task.Run(() =>
            {
                foreach (var (category, paths) in dirs)
                {
                    if (categories.Contains(category)) continue;
                    List<string>? indexed = null;
                    foreach (string p in paths)
                    {
                        if (p.StartsWith('\u0000'))
                        {
                            indexed ??= LibraryStore.IndexedPathsRaw(category);
                            string prefix = p[1..];
                            if (indexed.Any(f => f.StartsWith(prefix, StringComparison.Ordinal))) { categories.Add(category); break; }
                        }
                        else if (ContainsLibraryFile(p, category)) { categories.Add(category); break; }
                    }
                }
            });
            foreach (string category in categories.OrderByDescending(c => c == _category))
            {
                Console.Error.WriteLine($"[libreria] cambiamenti nelle cartelle di {category}: la rileggo");
                await ScanCategoryAsync(category);
            }
        }
        catch (Exception ex) { Console.Error.WriteLine("[libreria] controllo automatico: " + ex.Message); }
        finally { _autoScanning = false; }
    }

    /// <summary>Uno sguardo limitato dentro una cartella appena comparsa (al massimo 4000 voci).</summary>
    private static bool ContainsLibraryFile(string dir, string category)
    {
        try
        {
            if (!Directory.Exists(dir)) return false;
            int seen = 0;
            foreach (string f in Directory.EnumerateFiles(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.ReparsePoint }))
            {
                if (LibraryStore.IsLibraryFile(f, category)) return true;
                if (++seen > 4000) return false;
            }
        }
        catch { }
        return false;
    }

    /// <summary>Dischi di rete e rclone: niente avvisi del sistema, un controllo ogni tanto.</summary>
    private async Task ScanSlowMountsAsync()
    {
        foreach (string category in LibraryStore.FolderCategories)
        {
            if (!LibraryStore.GetRoots(category).Any(r => MacStorage.IsSlowMount(r) && Directory.Exists(r))) continue;
            await ScanCategoryAsync(category);
        }
    }
}
