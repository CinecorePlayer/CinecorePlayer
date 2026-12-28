// cinecore-voice: dove canta (o parla) una voce in un pezzo di brano, con il classificatore di suoni di macOS
// (SoundAnalysis, SNClassifierIdentifier.version1: modello addestrato da Apple, gira sul Neural Engine, niente download).
// Chiamato dall'app (MacVoiceDetector.cs) tramite ProcessLauncher.
// Uso: cinecore-voice <campioni.f32> <frequenza>
// Il file contiene float32 mono little-endian. Stampa una riga per secondo: "<secondo> <voce 0-100> <musica 0-100>".
import AVFoundation
import Foundation
import SoundAnalysis

final class Collector: NSObject, SNResultsObserving {
    // Etichette di voce del modello e il loro peso: il canto conta pieno, il parlato quasi, il canticchiato meno.
    static let voice: [String: Double] = ["singing": 1, "choir_singing": 1, "rapping": 1, "yodeling": 1, "speech": 0.85,
                                          "humming": 0.6, "shout": 0.7, "yell": 0.7]
    var windows: [(start: Double, end: Double, voice: Double, music: Double)] = []
    var failure: Error?

    func request(_ request: SNRequest, didProduce result: SNResult) {
        guard let r = result as? SNClassificationResult else { return }
        var voice = 0.0, music = 0.0
        for c in r.classifications {
            if let w = Collector.voice[c.identifier] { voice = max(voice, c.confidence * w) }
            if c.identifier == "music" { music = c.confidence }
        }
        windows.append((r.timeRange.start.seconds, (r.timeRange.start + r.timeRange.duration).seconds, voice, music))
    }
    func request(_ request: SNRequest, didFailWithError error: Error) { failure = error }
}

let args = CommandLine.arguments
guard args.count >= 3, let rate = Double(args[2]), rate > 0, let data = FileManager.default.contents(atPath: args[1]), data.count >= 4 else {
    FileHandle.standardError.write("uso: cinecore-voice <campioni.f32> <frequenza>\n".data(using: .utf8)!)
    exit(2)
}
let count = data.count / 4
let format = AVAudioFormat(commonFormat: .pcmFormatFloat32, sampleRate: rate, channels: 1, interleaved: false)!
let analyzer = SNAudioStreamAnalyzer(format: format)
let collector = Collector()
do {
    let request = try SNClassifySoundRequest(classifierIdentifier: .version1)
    // Finestre di 1,5 s ogni 0,5 s: abbastanza corte per seguire l'entrata della voce, lunghe per non scambiare un synth.
    request.windowDuration = CMTime(seconds: 1.5, preferredTimescale: 48000)
    request.overlapFactor = 2.0 / 3.0
    try analyzer.add(request, withObserver: collector)
} catch {
    FileHandle.standardError.write("cinecore-voice: \(error)\n".data(using: .utf8)!)
    exit(1)
}
let chunk = 32768
data.withUnsafeBytes { (raw: UnsafeRawBufferPointer) in
    let samples = raw.bindMemory(to: Float.self)
    var from = 0
    while from < count {
        let n = min(chunk, count - from)
        let buffer = AVAudioPCMBuffer(pcmFormat: format, frameCapacity: AVAudioFrameCount(n))!
        buffer.frameLength = AVAudioFrameCount(n)
        buffer.floatChannelData![0].update(from: samples.baseAddress! + from, count: n)
        analyzer.analyze(buffer, atAudioFramePosition: AVAudioFramePosition(from))
        from += n
    }
}
analyzer.completeAnalysis()
if let failure = collector.failure {
    FileHandle.standardError.write("cinecore-voice: \(failure)\n".data(using: .utf8)!)
    exit(1)
}
// Per ogni secondo: la media delle finestre che lo coprono (ogni secondo e' coperto da tre finestre).
let seconds = Int((Double(count) / rate).rounded(.up))
var out = ""
for s in 0..<seconds {
    let lo = Double(s), hi = Double(s + 1)
    var v = 0.0, m = 0.0, n = 0.0
    for w in collector.windows where w.end > lo && w.start < hi {
        let overlap = min(w.end, hi) - max(w.start, lo)
        v += w.voice * overlap; m += w.music * overlap; n += overlap
    }
    let voice = n > 0 ? v / n : 0, music = n > 0 ? m / n : 0
    out += "\(s) \(Int((voice * 100).rounded())) \(Int((music * 100).rounded()))\n"
}
FileHandle.standardOutput.write(out.data(using: .utf8)!)
