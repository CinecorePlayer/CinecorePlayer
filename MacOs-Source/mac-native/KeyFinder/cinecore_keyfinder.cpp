// cinecore-keyfinder: tonalita' di un brano con libKeyFinder (Mixxx, GPL-3.0-or-later), programma a parte chiamato
// dall'app (KeyDetector.cs) tramite ProcessLauncher. Uso: cinecore-keyfinder <campioni.f32> <frequenza> [secondi_pezzo]
// Il file contiene float32 mono little-endian. Stampa "key <n>" (0-11 maggiori da Do, 12-23 minori da Do, -1 silenzio)
// e "seg <n>" per ogni pezzo: l'app ne ricava la sicurezza (quanti pezzi confermano la tonalita').
#include <keyfinder/keyfinder.h>
#include <cstdio>
#include <cstdlib>
#include <vector>

static int ToCinecore(KeyFinder::key_t k)
{
    if (k == KeyFinder::SILENCE) return -1;
    int fromA = static_cast<int>(k) / 2;
    bool minor = static_cast<int>(k) % 2 == 1;
    return (fromA + 9) % 12 + (minor ? 12 : 0);
}

int main(int argc, char** argv)
{
    if (argc < 3) { std::fprintf(stderr, "uso: cinecore-keyfinder <campioni.f32> <frequenza> [secondi_pezzo]\n"); return 2; }
    unsigned rate = static_cast<unsigned>(std::atoi(argv[2]));
    double segmentSeconds = argc > 3 ? std::atof(argv[3]) : 15;
    std::FILE* f = std::fopen(argv[1], "rb");
    if (!f || rate == 0) return 2;
    std::vector<float> pcm;
    float buffer[16384];
    size_t got;
    while ((got = std::fread(buffer, sizeof(float), 16384, f)) > 0) pcm.insert(pcm.end(), buffer, buffer + got);
    std::fclose(f);
    if (pcm.empty()) return 2;
    try
    {
        KeyFinder::KeyFinder finder;
        auto make = [&](size_t from, size_t count) {
            KeyFinder::AudioData audio;
            audio.setFrameRate(rate);
            audio.setChannels(1);
            audio.addToSampleCount(static_cast<unsigned>(count));
            for (size_t i = 0; i < count; i++) audio.setSample(static_cast<unsigned>(i), pcm[from + i]);
            return audio;
        };
        std::printf("key %d\n", ToCinecore(finder.keyOfAudio(make(0, pcm.size()))));
        size_t segment = static_cast<size_t>(segmentSeconds * rate);
        for (size_t from = 0; segment > 0 && from + segment / 2 <= pcm.size(); from += segment)
        {
            size_t count = std::min(segment, pcm.size() - from);
            std::printf("seg %d\n", ToCinecore(finder.keyOfAudio(make(from, count))));
        }
    }
    catch (const std::exception& e) { std::fprintf(stderr, "keyfinder: %s\n", e.what()); return 1; }
    return 0;
}
