# whisper.cpp for Diduny on Windows

Spec: `docs/windows-handoff/specs/10-p5-dictation-depth.md` §9.2. Pin: whisper.cpp **v1.9.5** (the Mac pin,
`WHISPER_TAG` in `scripts/build_whisper_xcframework.sh`), commit `d1be6fde11ac6e0407606b4e42fe72d34add8037`.

`Diduny.Win.Native.csproj` copies `prebuilt/win-<arch>/*.dll` next to the exe (and the test host).
C# calls only `diduny_whisper.dll` (`src/Diduny.Win.Native/Whisper/WhisperNative.cs`).

## Files

| File | What |
|---|---|
| `diduny_whisper.c` | The shim: flat `dw_*` functions, so C# never marshals `whisper_full_params`. Wide paths (`_wfopen` + model loader), CPU backends loaded from the shim's own folder. `dw_vad_init` clears the LSTM state, which whisper.cpp leaves uninitialized (see below). |
| `build.ps1` | Builds whisper.cpp from source (CMake + MSVC, spec flags) and the shim. Needs VS 2022 Build Tools. |
| `prebuilt/win-x64/`, `prebuilt/win-arm64/` | The dlls in use today (see below). |

## Where the checked-in dlls come from

This machine had no MSVC or CMake, so the whisper.cpp dlls are the **official prebuilt Windows binaries** of the
same commit, and the shim was compiled with Zig 0.13.0 (`zig cc`, MinGW/UCRT target) against import libraries
made by `zig dlltool` from the dlls' export tables. `build.ps1` replaces both with an MSVC source build.

- Release: https://github.com/ggml-org/whisper.cpp/releases/tag/b5454 (the CI build of the v1.9.5 commit; the
  `v1.9.5` release itself has no assets; `git compare b5454...v1.9.5` is identical).
- `whisper-bin-x64.zip` sha256 `6ba69e3482d7826214f90a6a9c84ca07782aec1e1d0c6a7c30c994fd5d816ccb`
- `whisper-bin-win-cpu-arm64.zip` sha256 `28c37e7b598c3d9bbfef94f3bd67f2ee6f12b7c86f3da5edcf5e4308d615ff6d`
- Both digests match the ones GitHub publishes for the assets.
- Headers for the shim: `include/whisper.h`, `ggml/include/ggml*.h` at tag `v1.9.5`.
- Zig: https://ziglang.org/download/0.13.0/zig-windows-x86_64-0.13.0.zip, sha256
  `d859994725ef9402381e557c60bb57497215682e355204d754ee3df75ee3c158` (matches ziglang.org/download/index.json).

Kept from the archives: `whisper.dll`, `ggml.dll`, `ggml-base.dll`, the CPU backends (x64: 9 `ggml-cpu-<isa>.dll`
variants chosen at run time by `GGML_BACKEND_DL`; arm64: `ggml-cpu.dll` + `libomp140.aarch64.dll`). Dropped:
the CLI tools, `parakeet.dll`, `llama.dll`, `SDL2.dll`.

GPU (Q21): the official x64 archive is CPU only. The CPU path always works; Vulkan needs the source build
(`build.ps1 -Vulkan`). `dw_init` asks for the GPU and ggml falls back to the CPU when no GPU backend loads.

### SHA-256 of the checked-in dlls

```
6f1396f55c40aca156def469905b9135fbfa32fb061aded61c7c7935013778fe  win-x64/diduny_whisper.dll
bede0d6b2d387236ecd2b5dd676d51c8984b5b6e0ae461a12174e9c01345c5f0  win-x64/ggml-base.dll
d8f5c56ea490394eeae8b271650f2647aecd039a542d6df9e0140726e62a4603  win-x64/ggml-cpu-alderlake.dll
74127b40abd4f595d9db6af0fa313a02e18ff42fc228bfa05281e7c788dd4507  win-x64/ggml-cpu-cannonlake.dll
4b11c427b844eeac87529af9a8d94b35aad2024666beb2a35e59fe3077e4b81e  win-x64/ggml-cpu-cascadelake.dll
1306b1014c8118d27234d8ddc0e66ced1f8c8476bf85071595fd182ea9b7263b  win-x64/ggml-cpu-haswell.dll
2b4dc4c66e7d8fe2807283816e9cf3b7f7d0556f59df34069871e37eab8aed40  win-x64/ggml-cpu-icelake.dll
04edbdebc01a1d421062a960881a4f34d520d99693999518243f332406444c6e  win-x64/ggml-cpu-sandybridge.dll
1774714cf93621406ff35344b54715619a83242ae3e331e44d98a3b35ce801be  win-x64/ggml-cpu-skylakex.dll
f060318772c4c2dbac312bbfff6ea700b85dbc502bb38585a7186d06d549301a  win-x64/ggml-cpu-sse42.dll
4b4b05caba40d4309b5d710ef74c59ba190516b8489f27bdb1ba11ae33c6e9d3  win-x64/ggml-cpu-x64.dll
31fe18616d872af9b6134b47a6dff8072ae4ecbe5df0273f4f8dc36766c9db8e  win-x64/ggml.dll
034396d75bb5720c1851674ff64a96192b58f6927b68d334ebd254ce6cad9674  win-x64/whisper.dll
6452ac9e313b45f8c05dd6cea8cd588970b5068a8d9e299f3aa0e5778bb2478d  win-arm64/diduny_whisper.dll
7c8698821411149cfdebf587a26263bcb43e7ab396759e24eb641f665b10b45e  win-arm64/ggml-base.dll
139a72c067da8862aea7d19246668884852c444af343761c1535dc32bed2ad81  win-arm64/ggml-cpu.dll
bd4a483fd315a95a66f43283c710f77d42cc13315829cb0a3ecffc30b843ac9f  win-arm64/ggml.dll
d2649698fc68466ee88cf58ae3ab0fab106f29326e83aaaa5643d30651a962e3  win-arm64/libomp140.aarch64.dll
48214430bbfce6cd656125c06d1c368286412681dab0242061c5cafa57913419  win-arm64/whisper.dll
```

## Runtime dependency

The official dlls link the MSVC runtime (`MSVCP140.dll`, `VCRUNTIME140.dll`, `VCRUNTIME140_1.dll`, x64 also
`VCOMP140.DLL`). They are not checked in. The release must ship them app-local from the VS redist folder or the
installer must require the VC++ 2015-2022 redistributable. `// OPEN-QUESTION` for the release stream (DECISIONS 3).

## Rebuild the shim with Zig (what was done)

```powershell
# from a folder with the extracted archives and headers; the .def files list each dll's export table
zig dlltool -m i386:x86-64 -d whisper.def -l whisper.lib   # .def = LIBRARY + EXPORTS of whisper_* names
zig dlltool -m i386:x86-64 -d ggml.def -l ggml.lib
zig cc -target x86_64-windows-gnu -shared -O2 -o diduny_whisper.dll diduny_whisper.c -I <headers> whisper.lib ggml.lib
# arm64: -m arm64, -target aarch64-windows-gnu
```

## VAD state after init

whisper.cpp v1.9.5 `whisper_vad_init_context` allocates the Silero LSTM `h_state`/`c_state` and never clears them;
`whisper_vad_detect_speech_no_reset` starts from them. The first VAD context in a process gets zeroed pages, but one
made after any whisper or VAD context was freed reuses that heap memory: the LSTM saturates and every frame gets
the same probability (~0.35), so "Stop after silence" never fires. `dw_vad_init` calls `whisper_vad_reset_state`.
Regression test: `Vad_hears_speech_after_cancelled_runs_and_freed_contexts` (`WhisperNativeTests`).
