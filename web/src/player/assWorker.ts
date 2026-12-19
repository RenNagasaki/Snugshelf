import 'jassub/dist/worker/worker.js';
import { guardGpuContexts, probeOffscreenGpu } from './gpuContextGuard';

// JASSUB's worker only exposes its renderer on load and builds it on the first message, after this line ran.
guardGpuContexts(OffscreenCanvas.prototype, probeOffscreenGpu);
