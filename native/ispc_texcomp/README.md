# ISPC BC1 encoder

Intel's [ISPC Texture Compressor](https://github.com/GameTechDev/ISPCTextureCompressor) (MIT, see `LICENSE.txt`),
built for x64 Windows and arm64 and x86_64 macOS. OrthoStreamXP uses only its BC1 encoder (`CompressBlocksBC1`), from
`src/OrthoStreamXP/Textures/Dds/IspcBc1.cs`; when the platform library cannot be loaded, the program falls back to its own
encoder.

On Windows, for 4096 px aerial textures it encodes BC1 6-8 times faster than the built-in range fit (Ryzen 7 9800X3D,
the 13-level chain on one thread: ~60 ms against ~370 ms; ~12 ms against ~95 ms on 4 threads) and 0.1-0.4 dB PSNR
better at the full size, 0.4-0.9 dB at the smaller levels. `IspcBc1` replaces its one-colour blocks (ISPC lands up
to a 565 step off a flat colour) with the endpoint pair that mixes closest, keeps every block in the opaque
four-colour mode, and refines every other block's two colours by least squares (`Bc1Refinement`, two passes, as
nvtt's fast mode does; ISPC fits a block once): about 0.4 dB closer on cached Bing imagery, the chain ~46 ms
instead of ~11 ms on 4 threads.

The DLL is checked in, built by `build.ps1` from pinned sources (compressor commit `79ddbc9`, ISPC v1.31.0), with
Intel's flags plus an AVX-512 target; ISPC picks SSE2, SSE4, AVX, AVX2 or AVX-512 by the CPU at run time. To
rebuild, with the Visual Studio C++ build tools (x64) installed:

```powershell
.\native\ispc_texcomp\build.ps1
```

## macOS

The checked-in `libispc_texcomp.dylib` contains both arm64 and x86_64 slices. Standard .NET builds use
the checked-in library. To rebuild from the repository root on Apple Silicon with Xcode Command Line Tools
and ISPC 1.32.0 installed:

```sh
bash native/ispc_texcomp/build-macos.sh
```

The script verifies the pinned Intel compressor source (`79ddbc90334fc31edd438e68ccb0fe99b4e15aab`)
and upstream ISPC 1.31.0 archive by SHA-256. It uses ISPC 1.32.0 for arm64 NEON and the upstream 1.31.0
compiler for x86_64 SSE2, SSE4, AVX, AVX2 and AVX-512 dispatch, compiling with Clang and the Apple SDK.
Both slices target macOS 11.0 at the library ABI level.

Both slices export only `void CompressBlocksBC1(const rgba_surface* src, uint8_t* dst)` with C linkage.
The surface holds the RGBA pointer followed by signed 32-bit width, height and stride. The script
checks its size and field offsets for each target. It also checks the two architectures, install ID
`@loader_path/libispc_texcomp.dylib`, sole dependency `/usr/lib/libSystem.B.dylib`, lack of rpaths and
the export, then ad-hoc signs and verifies both slices before replacing the checked-in file.

Inspect a built copy using `file`, `lipo -archs`, `otool -arch all -L`, `nm -arch all -gU` and
`codesign --verify --strict --all-architectures`. Ship Intel's MIT notice from [LICENSE.txt](LICENSE.txt)
with the library in the release notices. Sign the nested library with the application identity
when signing the enclosing app bundle.
