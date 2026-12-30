# Other projects MicPilot builds on

Licences were checked at the source on 29 December 2026. The full texts must be included with every release.

## In the program

| Project | Used for | Licence |
|---|---|---|
| [.NET](https://github.com/dotnet/runtime) | everything | MIT |
| [NAudio](https://github.com/naudio/NAudio) | Windows audio | MIT |
| [WebRtcVadSharp](https://github.com/ladenedge/WebRtcVadSharp), with WebRTC's voice detector | telling speech from noise | MIT (WebRTC: BSD 3-Clause) |
| [RNNoise.Net](https://github.com/Yellow-Dog-Man/RNNoise.Net), with [RNNoise](https://github.com/xiph/rnnoise) | noise cancellation | MIT (RNNoise: BSD 3-Clause) |
| [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx), with [ONNX Runtime](https://github.com/microsoft/onnxruntime) | running the voice models | Apache-2.0 (ONNX Runtime: MIT) |
| [VoxLock](https://github.com/arbazsiddiqui/voxlock), [SVD 7.49M](https://huggingface.co/Hansda/VoxLock-SVD-7.49M) | only my voice | Apache-2.0, see `src/MultiMic.Voice/Model/NOTICE.txt` |
| [3D-Speaker CAM++](https://github.com/modelscope/3D-Speaker) | recognising the speaker | Apache-2.0 |

## Installed beside it

| Project | Used for | Licence |
|---|---|---|
| [usbip-win2](https://github.com/vadimgrn/usbip-win2) | driver behind the virtual microphone | BSD 2-Clause |

## Optional, for translation and notes

| Project | Used for | Licence |
|---|---|---|
| [llama.cpp](https://github.com/ggml-org/llama.cpp) | runs Gemma | MIT |
| [CrispASR](https://github.com/CrispStrobe/CrispASR) | runs the voices | MIT |
| NVIDIA CUDA runtime files that come with both | speed | NVIDIA's own terms; check before passing them on |
| [Gemma 4 E4B](https://huggingface.co/google/gemma-4-E4B-it) | understanding and translating | Apache-2.0 |
| [Qwen3-TTS 1.7B](https://huggingface.co/Qwen/Qwen3-TTS-12Hz-1.7B-Base) | English voice | Apache-2.0 |
| [Chatterbox](https://huggingface.co/ResembleAI/chatterbox) | Hindi voice | MIT |

## Only for building

[Zig](https://ziglang.org) (MIT) compiles the camera; its Windows headers and runtime come from mingw-w64. [xunit](https://github.com/xunit/xunit) (Apache-2.0) runs the tests.
