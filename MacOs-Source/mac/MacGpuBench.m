// Velocita' vera della GPU per il preset Automatico di madVR (GpuCalibration.cs): lo stesso tipo di lavoro degli
// shader di ingrandimento e riduzione (64 letture per pixel pesate da una curva, a 16 bit in virgola mobile), ripetuto
// per il tempo chiesto. Il tempo e' quello della GPU (GPUStartTime/GPUEndTime), non quello d'attesa.
// Conta il lavoro piu' veloce: un'altra app puo' solo rallentare. Si usa a piena potenza: in risparmio energetico macOS
// limita la GPU di continuo e il risultato dipende da cos'altro gira (M4: da 16 a 25 contro 52).
#import <Foundation/Foundation.h>
#import <Metal/Metal.h>

static NSString *const Source = @"#include <metal_stdlib>\n"
"using namespace metal;\n"
"kernel void bench(texture2d<float, access::sample> src [[texture(0)]], texture2d<float, access::write> dst [[texture(1)]],\n"
"                  uint2 id [[thread_position_in_grid]]) {\n"
"  constexpr sampler s(coord::pixel, filter::nearest, address::clamp_to_edge);\n"
"  float2 p = float2(id) * 1.37 + 0.31, base = floor(p); float2 f = p - base; float4 sum = 0; float total = 0;\n"
"  for (int y = -3; y <= 4; y++) for (int x = -3; x <= 4; x++) {\n"
"    float d = length(float2(x, y) - f);\n"
"    float w = d < 3.24 ? sin(d * 3.1 + 0.01) * cos(d * 0.97) / (d + 0.01) : 0;\n"
"    sum += src.sample(s, base + float2(x, y)) * w; total += w; }\n"
"  dst.write(sum / max(abs(total), 0.001), id); }\n";

/// Milliardi di campioni al secondo (il lavoro piu' veloce, a frequenza salita); 0 se non riesce.
__attribute__((visibility("default"))) double CinecoreGpuBench(double seconds) {
    @autoreleasepool {
        id<MTLDevice> device = MTLCreateSystemDefaultDevice();
        id<MTLCommandQueue> queue = [device newCommandQueue];
        id<MTLLibrary> library = [device newLibraryWithSource:Source options:nil error:nil];
        id<MTLFunction> function = [library newFunctionWithName:@"bench"];
        id<MTLComputePipelineState> pipeline = function ? [device newComputePipelineStateWithFunction:function error:nil] : nil;
        if (!queue || !pipeline) return 0;
        const NSUInteger W = 1280, H = 720;
        MTLTextureDescriptor *d = [MTLTextureDescriptor texture2DDescriptorWithPixelFormat:MTLPixelFormatRGBA16Float width:W height:H mipmapped:NO];
        d.usage = MTLTextureUsageShaderRead | MTLTextureUsageShaderWrite;
        d.storageMode = MTLStorageModePrivate;
        id<MTLTexture> a = [device newTextureWithDescriptor:d], b = [device newTextureWithDescriptor:d];
        if (!a || !b) return 0;
        NSMutableArray<NSNumber *> *times = [NSMutableArray array];
        const double jobSamples = 4.0 * W * H * 64;
        CFAbsoluteTime end = CFAbsoluteTimeGetCurrent() + MIN(MAX(seconds, 0.1), 2);
        do {
            @autoreleasepool {
                id<MTLCommandBuffer> work = [queue commandBuffer];
                id<MTLComputeCommandEncoder> e = [work computeCommandEncoder];
                [e setComputePipelineState:pipeline];
                for (int i = 0; i < 4; i++) {
                    [e setTexture:(i & 1 ? b : a) atIndex:0]; [e setTexture:(i & 1 ? a : b) atIndex:1];
                    [e dispatchThreads:MTLSizeMake(W, H, 1) threadsPerThreadgroup:MTLSizeMake(16, 16, 1)];
                }
                [e endEncoding]; [work commit]; [work waitUntilCompleted];
                double t = work.GPUEndTime - work.GPUStartTime;
                if (work.status == MTLCommandBufferStatusCompleted && t > 0) [times addObject:@(t)];
            }
        } while (CFAbsoluteTimeGetCurrent() < end);
        if (times.count < 4) return 0;
        [times sortUsingSelector:@selector(compare:)];
        double t = times[0].doubleValue; // il piu' veloce: un'altra app che usa la GPU puo' solo rallentare
        return jobSamples / t / 1e9;
    }
}
