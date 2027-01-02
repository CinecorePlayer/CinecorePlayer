using System;
using System.Collections.Generic;

namespace CinecoreMac;

/// <summary>
/// Navigatore di un disco con i menu (MacDvdNav per i DVD, MacBlurayNav per i menu HDMV dei Blu-ray): il disco si
/// "suona" come un lettore da tavolo, ne esce un flusso continuo per il motore (MacDiscStream) e i pulsanti li disegna
/// l'app sopra il video (DvdMenuView). VideoHostClient e MainWindow lavorano solo con questa interfaccia.
/// </summary>
internal interface IDiscNav
{
    string Root { get; }
    bool IsBluray { get; }
    bool InMenu { get; }
    int Buttons { get; }
    int SelectedButton { get; }
    int Title { get; }
    int Chapter { get; }
    double Duration { get; }
    /// <summary>Un titolo lungo (il film): con madVR / MPC-VR passa al motore scelto.</summary>
    bool InFeature { get; }
    /// <summary>Cosa aprire per il film con madVR / MPC-VR: gruppo VTS_xx (DVD) o numero della playlist (Blu-ray).</summary>
    int TitleSet { get; }
    double GenerationStartTitle { get; }
    double CurrentTitleTime { get; }
    int ClutVersion { get; }
    string SubtitlePalette();
    string Url { get; }
    int CurrentGeneration { get; }
    /// <summary>Generazione che il motore sta mostrando (la lettura in anticipo puo' essere gia' oltre).</summary>
    int EngineGeneration { get => 0; set { } }
    double EnginePosition { get; set; }
    double TitleTime(double enginePosition);
    List<double> Chapters();
    void Move(string direction);
    void Activate();
    bool Hover(int x, int y);
    bool Click(int x, int y);
    bool Menu(int menu);
    bool GoUp();
    void Seek(double seconds);
    bool PlayTitleAt(int title, double seconds);
    void PlayChapter(int chapter);
    MacDvdNav.Overlay? OverlayAt(double enginePosition);
    bool Wide { get; }
    int FrameWidth { get; }
    int FrameHeight { get; }
    event Action<string>? Restart;
    event Action? Changed;
}
