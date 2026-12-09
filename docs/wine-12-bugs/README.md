# Wine 12.0-rc1 on Apple silicon: findings for bug reports

Found while porting TrackMania Nations Forever (32-bit x86, DirectX 9) on native ARM64 macOS Wine 12.0-rc1
(macOS 27.2, Apple Silicon, FEX-Emu 2612 `libwow64fex.dll` as the x86 emulator, MoltenVK 1.4.2, DXVK 3.2.1).
Each entry: what happens, how to reproduce, what we measured, the fix we use, and what to tell upstream.
Gamey recipe files: `recipes/engines/wine-12.0-rc1-arm64.yml`, `recipes/patches/wine-arm64-macos-cpu-id-regs.yml`.

## 1. `mrs xN, CTR_EL0` / `DCZID_EL0` trap on macOS: FEX-Emu's WoW64 module cannot start (Wine)

- **Symptom:** every 32-bit process dies right after `libwow64fex.dll` loads:
  `err:virtual:virtual_setup_exception stack overflow 480 bytes addr 0x…2754 stack 0x100000e20 (0x100000000-0x100001000-0x1000ffb80)`.
- **Reproduce:** native ARM64 build, `reg add HKLM\Software\Microsoft\Wow64\x86 /ve /d libwow64fex.dll /reg:64`,
  copy `lib/wine/i386-windows` into `syswow64`, then `wine C:\windows\syswow64\cmd.exe /c ver`.
- **Measured:**
  - lldb (`EXC_BAD_INSTRUCTION`, subcode `0xd53b0028` = `mrs x8, CTR_EL0`) at `libwow64fex.dll+0x1115cc`.
    FEX reads CTR_EL0 for instruction-cache maintenance of its JIT (other sites: `+0x1d08a0` CTR_EL0; `+0x19bbc4`, `+0x1cf828`, `+0x1d0764` DCZID_EL0).
  - Wine's `ill_handler` (`dlls/ntdll/unix/signal_arm64.c`) emulates only `mrs xN, CurrentEL`. On Linux the kernel lets EL0 read
    CTR_EL0/DCZID_EL0 (or emulates them); on macOS they trap, so Windows code sees `EXCEPTION_ILLEGAL_INSTRUCTION`.
  - Wine then calls FEX's `BTCpuResetToConsistentState` (`+0x112728`), which loads `[TEB+0x1500]` and dereferences it
    (`ldr x25,[x20,#0x40]` at `+0x112754`). FEX hasn't set that thread data up yet (it was still initialising), so it
    faults again, the exception handler recurses until the 1 MB thread stack is gone. No `dispatch_exception` is logged before the overflow.
- **Fix we use (`wine-arm64-macos-cpu-id-regs`):** emulate both reads in `ill_handler` under `#ifdef __APPLE__`:
  CTR_EL0 = `0x8444c004` (64-byte lines, never larger than the real ones), DCZID_EL0 = `0x10` (DZP set, DC ZVA prohibited). Result: 32-bit `cmd.exe` runs through FEX ("Microsoft Windows 10.0.19045"), exit code 0.
- **Open question for Wine:** should macOS ARM64 emulate these reads in `ill_handler` like `CurrentEL`? The CTR_EL0 value is a guess based on Asahi Linux's M1 value, not read from hardware.
- **For FEX-Emu:** `BTCpuResetToConsistentState` should tolerate an uninitialised thread (NULL at `TEB+0x1500`) instead of dereferencing it, so an early exception does not turn into unbounded recursion.

## 2. `syswow64` stays empty on a new ARM64 prefix, `wineboot` fails silently (Wine, ARM64 macOS)

- **Symptom:** after `wineboot --init` on a 64-bit prefix, `drive_c/windows/syswow64` is empty. 32-bit programs: `wine: failed to open "C:\windows\syswow64\cmd.exe"`.
- **Measured (`WINEDEBUG=+wineboot,+process,+file`):** wineboot starts `rundll32.exe` for `PreInstall` and `DefaultInstall`; for the i386 machine it logs
  `start_rundll32 machine 14c starting C:\windows\syswow64\rundll32.exe`, then `NtCreateUserProcess … get_nt_and_unix_names -> c0000034`
  (file not found): the process is never created and wineboot reports "configuration … has been updated". The server does list `machines={aa64,014c,8664}`.
  The i386 `rundll32.exe` that would create the 32-bit files does not exist yet, and nothing else creates it. Intel (x86_64) prefixes of the same Wine are filled (860+ files), so the ARM64 path misses a step.
- **Workaround (Gamey `Wow64Seed`):** copy `lib/wine/i386-windows/*` into `syswow64`, then `wineboot --update --force` so `Wow64Install` runs.
- **For Wine:** wineboot should report that the Wow64Install helper failed to start, and the i386 `rundll32.exe` (or all 32-bit fake DLLs) should be created for ARM64 hosts.

## 3. Wine's ARM64 loader needs a profile-backed entitlement; build details that bite (Wine build, macOS 27)

- `wine.app` needs `com.apple.developer.cross-architecture-support` (profile + real signing identity). Ad hoc signing crashes at launch (Wine's configure warns).
- The profile's app ID must be wine.app's `CFBundleIdentifier` (Wine's `loader/wine_info.plist.in` says `org.winehq.wine`). Gamey's step `bundle-id` takes it from the profile.
- `PROVISIONING_PROFILE` with a space in the path (`~/Library/Application Support/…`) breaks `make` (`No rule to make target '/Users/…/Application'`). Wine's makefile should quote it.
- `--enable-archs=aarch64,i386` (not `arm64`; `configure: error: Unknown cross-compilation architecture 'arm64'`).
- macOS removes `DYLD_*` variables for the signed loader's children, so FreeType/GnuTLS/MoltenVK/GStreamer are not found through `DYLD_FALLBACK_LIBRARY_PATH` (Wine: "cannot find the FreeType font library"). We add `@loader_path/../..` rpaths to `lib/wine/aarch64-unix/*.so`.
- With the loader signed this way, lldb cannot attach unless `com.apple.security.get-task-allow` is added (debug copy of the engine re-signed with both entitlements).

## 4. Intel (x86_64, Rosetta) Wine 12.0-rc1: 32-bit TrackMania crashes in `wow64cpu.dll` (open)

- **Symptom:** the game starts, loads DXVK's `d3d9.dll`, then the game's own crash log (`Documents/TmForever/LogCrash_7BC01239.txt`) reports an access violation at `wow64cpu.dll+0x1239`
  (reads 0x2DC1, `esp` not on the thread's stack) after many intentional SEH access violations of `TmForever.exe`.
- **Status:** not analysed further; the native ARM64 path was pursued first. Hypothesis (not proven): exception/context-restore path of `wow64cpu` under Rosetta.

## 5. Upstream DXVK 3.2.1 finds no adapter on MoltenVK (DXVK / MoltenVK, not a Wine bug)

- **Symptom:** the 32-bit DXVK `d3d9.dll` loads under FEX, finds `vkGetInstanceProcAddr` in `winevulkan.dll`, enumerates the device and rejects it:
  `Found device: Apple M3 Max (MoltenVK 0.2.2210)` / `Skipping: Device does not support required feature 'geometryShader'` / `DXVK: No adapters found`.
- **Cause:** Metal has no geometry shaders, so MoltenVK cannot expose `geometryShader`; DXVK 3.x requires it.
- **Candidate:** the macOS fork `metalsharp/DXVK-MacOS` (v3.1.1-macos.5, built on Gcenx's line) with its own MoltenVK. Not tried yet.

### 5a. DXVK-MacOS 3.1.1-macos.5 + its MoltenVK: fixed-function fragment shader fails in Metal (third-party fork)

- **Setup:** native ARM64 Wine 12.0-rc1, FEX, `metalsharp/DXVK-MacOS` v3.1.1-macos.5 (`dxvk-…-i386`, log says `DXVK: v3.1.1-macos.3-334-g5d678113+`)
  with the MoltenVK of the same release (`Built by metalsharp/VKD3D-Proton-MacOS at 2178b901…`, reports "MoltenVK 0.2.2211"), merged into a private engine copy.
  With this MoltenVK DXVK accepts the device (the `geometryShader` rejection of stock MoltenVK is gone), creates a device and a 1280x960 swapchain.
- **Symptom:** `DxvkGraphicsPipeline: Failed to compile pipeline: VK_ERROR_INITIALIZATION_FAILED` for the shaders `FF VS` / `FF FS` (fixed function),
  and `Failed to create built-in graphics pipeline`.
- **Cause (MoltenVK log, `[mvk-error]`):** `Shader library compile failed (Error code 3)`:
  `program_source:554: error: use of undeclared identifier 'sampler_heapReduction'` in
  `texVal = float4(t2d[stage].sample(sampler_heap[_820], texcoord.xy, bias((float(int(sampler_heapReduction[_820]) >> 16) * 0.00390625))));`
  (also at lines 573, 581 for cube and 3D textures); the same source declares `spvDescriptorSet0_sampler_heapReduction` but never `sampler_heapReduction`,
  so the Metal source MoltenVK/SPIRV-Cross generated for DXVK's sampler-heap LOD-bias path is inconsistent.
- **Where to report:** `metalsharp/DXVK-MacOS` (and its MoltenVK source `metalsharp/VKD3D-Proton-MacOS`). Reproduce with any D3D9 title that uses fixed-function texturing under the DXVK lane.

#### 5a, root cause and workaround

- **Regression window:** `DXVK-MacOS` v3.1.1-macos.3 → .4 changes no DXVK code (`git diff a7ed93c e847475b`: the release workflow and `src/dxvk/mvk_metalfx.h`); it
  only switches the packaged MoltenVK from VKD3D-Proton-MacOS v5.0 to v6.0 (`2178b901`). macos.3 builds every pipeline, .4 and .5 fail: the bug is in that MoltenVK.
- **Mechanism (read from `patches/spirv-cross/metalsharp.diff` and `patches/moltenvk/metalsharp-vkmt.diff` at `2178b901`, not yet built or fixed by us):**
  MoltenVK emulates a sampler's LOD bias in the shader when Metal has none (`emulatesSamplerLodBias()`: Apple10 GPUs on macOS 26 have it, an M3 Max does not).
  SPIRV-Cross then emits `bias((float(int(<sampler>Reduction[i]) >> 16) * 0.00390625))` per sample and declares `constant uint* <sampler>Reduction = &spvDescriptorSet0.spvBufferSizeConstants[n];`
  in `fix_up_shader_inputs_outputs()` through `entry_func.fixup_hooks_in`, so only in the **entry function**. DXVK's fixed-function pixel shader samples inside a **helper function**,
  where `sampler_heapReduction` does not exist. The sibling feature (emulated image-view min LOD) has `is_image_min_lod_parameter()` to hand its word to helper functions; the sampler-bias word has no equivalent.
- **Workaround (Gamey feature `dxvk`):** `MVK_CONFIG_EMULATE_SAMPLER_LOD_BIAS=0` (documented in the same patch at `mvkGetEnvVarNumber("MVK_CONFIG_EMULATE_SAMPLER_LOD_BIAS", 1)`):
  macos.5 then builds all pipelines (0 failures, 0 `[mvk-error]`). Cost: D3D9 `MipMapLodBias` is ignored.
- **Fix for upstream:** pass the Reduction word into helper functions the way the min-LOD word is passed, or declare the pointer at file scope / in each function that samples.

## 6. Performance notes (not bugs): where the time goes for a 32-bit game on native ARM64 Wine + FEX

- **Measured (TrackMania menu, windowed 1280x960, Apple M3 Max, DXVK-MacOS macos.5, `MVK_CONFIG_PERFORMANCE_TRACKING=1`, Gamey debug tag `dxvk` → `fps-log`):**
  about 268 FPS uncapped (median of 300-frame windows, `300 / Δelapsed`), GPU time per command buffer ~0.8 ms, command-buffer encoding ~0.5 ms, main thread ~62 % of one core.
  The GPU is nearly idle; the limit is the CPU side (game thread under FEX + DXVK).
- **Fullscreen Retina "60 FPS" in the menu** looks like vsync at the mode's refresh rate (the windowed run is not capped); not a rendering limit. Needs checking in a race.
- **FEX options** (feature `fex-tuning`, all off by default): `no-tso` (`FEX_TSOENABLED=0`) gave +3 % in the menu (268 → 276 FPS); `no-smc-checks`, `reduced-x87`, `no-multiblock` not yet measured cleanly.
- **Hardware TSO is not used:** FEX's `TSOHandlerConfig` calls `UnixLib::TryEnableHardwareTSO()`, implemented in its Linux-only helper `libwow64fex.so` (`prctl(PR_SET_MEM_MODEL, TSO)`), which we do not ship and which cannot load on macOS.
  Without it FEX emulates x86 memory ordering with acquire/release instructions. Apple silicon has a hardware TSO mode (Rosetta uses it); whether macOS 27 exposes it to the `com.apple.developer.cross-architecture-support` entitlement and through which API is unknown to us.
  A macOS port of FEX's unix helper plus Wine plumbing for that API is the largest speed-up we can see; research item, no code yet.

## 7. Hardware TSO on macOS: the kernel interface (from the Kernel Debug Kit, macOS 27.3 / xnu-13432.61.2)

Not a Wine/FEX bug: the missing piece for FEX's hardware-TSO path. Public headers (SDK 27.2) have no TSO call; the open XNU source (macOS 26) has only the `ACTLR_EL1_EnTSO` define.
Everything below comes from the closed part of the 27.3 kernel (`kernel.development.t6031`) and is **private, undocumented kernel interface**: it can change without notice.

- **The switch is Mach trap #108, `thread_set_x86_64_compat_trap(mode)`** (1 argument). Calling convention as for any Mach trap on arm64:
  `x0 = mode; mov x16, #-108; svc #0x80`, result in `x0` (`KERN_SUCCESS` 0, `KERN_FAILURE` 5, `KERN_INVALID_ARGUMENT` 4).
  libsystem_kernel has no stub for it (`dyld_info -exports` shows only `___crossarch_trap`, BSD syscall 38, which is a stub: name 0 → `ENOTSUP`, else `EINVAL`).
- **Effect:** mode `1` sets the *calling thread's* machine flag word (thread+0x140) to 1, mode `0` clears it. The exception vectors clear and the return-to-user path (`no_asts`) sets
  `ACTLR_EL1` bit 1 (`EnTSO`) plus bit 4 (`EnAPFLG`), or bits 5 and 6 (`EnAFP`, `EnPRSV`) on the other core type, for threads whose flag bit 0 is set. So hardware TSO is **per thread**.
- **Gate:** the trap returns `KERN_FAILURE` unless the task flag `task+0x55c` bit 0 is set. `machine_task_process_signature` (exec-time code-signature processing) sets it when the
  binary has `com.apple.developer.cross-architecture-support` **or** `com.apple.developer.cross-architecture-support-unmanaged`. Our `wine.app` already has the first (it is what lets Wine run at all).
- **Inheritance:** `machine_thread_create` pre-sets the flag (value 3) only for Rosetta's translated x86_64 processes; `machine_thread_dup` copies it only when it is 3. A thread set with mode 1 is **not inherited**:
  every thread that runs FEX-generated code needs its own call (Linux's `prctl(PR_SET_MEM_MODEL)` is inherited, FEX relies on that).
- **Other cross-arch checks in the loader:** `load_machfile` / `load_segment` read the same two entitlements (low-memory segments, `-pagezero_size`); `com.apple.private.4k-pages` and `com.apple.private.custom-x18-abi` are separate (4K pages also via `posix_spawnattr_set_4k_page_size_np`).
- **`_Apple_TSO_jump_key`** is only a CPU-capability flag (used by `commpage_populate` and `is_rosetta_supported`), not the switch. `kern.cross_arch_supported` exists in 27.3, not in 27.2.1.
- **Reproduce (read-only):** `nm -arch arm64e kernel.development.t6031`; `llvm-objdump -d --macho --arch=arm64e --section=__TEXT_EXEC,__text`; the Mach trap table is `_mach_trap_table` in `__DATA_CONST,__const`,
  32-byte entries (`arg_count, u32_words`, function, munge, name); entry 108 → `_thread_set_x86_64_compat_trap`; `static_if` uses are listed in `__BOOTDATA,__static_if` (16-byte entries).
  The KDK is used for debugging only; this note names symbols and behaviour, not kernel disassembly.
- **Consequence for FEX/Wine:** FEX's helper (`libwow64fex.so`) must call trap 108 with mode 1 on the thread that calls `SetHardwareTSOControl`, **and on every later thread** (e.g. through `pthread_introspection_hook_install`, whose START event runs on the new thread, or a Wine thread-start hook).
  Threads that run JIT code without the flag while FEX assumes hardware TSO would show memory-ordering bugs.

### 7a. Verified on macOS 27.2.1 (the KDK is 27.3, the trap is already in 27.2.1) with `scripts/xarch-probe`

- `xarch-probe` (signed with our identity + profile): `trap 108, mode 1` → `KERN_SUCCESS`; `kern.cross_arch_supported` does not exist on 27.2.1, the trap works anyway.
- **Litmus (message passing, 40,000,000 iterations, two threads, variables on separate cache lines):** flag off: 109 and 136 forbidden-on-x86 outcomes; flag on: **0**;
  children of a flagged thread, not flagged themselves: **83** → the flag is **not inherited**, as the kernel code says.
- **x86 litmus as a 32-bit Windows program under FEX (`litmus32.c`, 40M iterations):** default FEX (software ordering) 0 hits in 6.9 s; `FEX_TSOENABLED=0` (no barriers) **5 hits**, 4.9 s;
  FEX + hardware TSO helper **0 hits, 4.9 s** (same speed as no barriers, ordering kept; ~29 % faster than software ordering in this memory-heavy loop).
- **Fork pitfall (found by crashing):** macOS fires a thread-start event (`pthread_introspection_hook`) for the sole thread of a *fork child*, inside libpthread's post-fork set-up. A hook that flags that thread or uses stdio
  there makes the child abort in malloc/stdio (`os_unfair_lock is corrupt, or owner thread exited without unlocking`, `_xzm_fork_lock_wait`, `localeconv_l`). Wine forks to start `explorer.exe`, so the helper skips any process whose
  `syscall(SYS_getpid)` differs from the one that asked for TSO, and uses raw `write` instead of stdio in the hook. A plain `fork()` from a flagged thread, and a child flagging its own thread later, are fine (probe `--fork`).
- **TrackMania:** runs with hardware TSO on (49 threads flagged, no crash). The menu is capped at 240 FPS by the game itself (profile: threads wait in `ulock_wait`/`read`), so there is no frame-rate difference to see there; a CPU-bound scene is needed.
- **Gamey:** the helper is `libwow64fex.so` built by the engine recipe (step `fex-unix-helper`), off unless `GAMEY_FEX_HW_TSO` is `1` or `log`; opt-in feature `fex-hw-tso` (`gamey bottle feature add <bottle> fex-hw-tso`), debug tag `fex-hw-tso-log`.

## 8. TrackMania race: black track, missing car, 16–36 FPS (open, under investigation)

- **Observed (user, A01-Race, windowed 1280x960, DXVK-MacOS macos.5 + its MoltenVK, hardware TSO on):** sky/stadium/HUD draw, track and walls black, car missing; FPS 16–36 with 237 ms spikes; menu was 240–350 FPS.
- **Logs show no errors** (DXVK d3d9 log: only `D3DUSAGE_DMAP is unsupported` x102 and `ConvertFormat: Unknown format ... NVHS` x10, NVIDIA's hardware shadow-map format; MoltenVK: no `[mvk-error]`).
- **Stutter cause (MoltenVK counters, `fps-log`):** the GPU stays near idle (~0.9 ms per command buffer), but during the race the number of freshly compiled Metal shaders goes from 11 to 58 (`Compile MSL into a MTLLibrary` avg 24.7 ms, max 335 ms; `Specialize a retrieved MTLFunction` avg 20 ms, max 143 ms): shaders compile when first used.
- **Pipeline archive can't be written:** `Binary archive ... .metalarchive can't be written: Failed to generate machO: ... expecting 'fragment' stage in pipeline no. '35'` (the MoltenVK/Metal side), so compiled pipelines are not kept for the next run.
- **MoltenVK warning:** `Fragment inputs at each vertex (vertex_value) read ... on this GPU: PerVertexKHR inputs are approximated by their interpolated value`.
- **Not yet known:** the cause of the black track / missing car. Candidates: the shadow path (the game asks for `NVHS` first), a DXVK/MoltenVK build issue with many-texture materials, or the hardware-TSO helper (this race had it on; no A/B yet). The game could not be driven automatically (`/file=` replay and `/bench` do not start anything useful), so the comparison needs a human race per setup.

## 9. Reference project `vakesz/TrackMania-MacOS` (read 2026-12-09, commit b071278): what applies to us

Independent project (MIT scripts, patches keep Wine's LGPL): TMNF/TMUF/ESWC/Original on Apple silicon under Rosetta with a patched Wine (pinned `9f8c4ae`), **D9VK** (`Sikarugir-App/d9vk` f229921, a DXVK 1.x-line fork) and stock MoltenVK (KhronosGroup `5189f8d`), plus x87sidecar. Their notes match several of our symptoms.

| Finding | Their fix | For us |
|---|---|---|
| TMNF compiles its HLSL materials at run time (`D3DXCompileShader` from `d3dx9_30.dll`, ~25 compiles even in the menu); Wine's HLSL compiler (vkd3d-shader) fails on some | Wine patches 0001 (`texm3x3` lowering), 0006 (legacy function targets), 0007 (legacy D3DX flag), 0012 (SM2/SM3 loop bounded by an int uniform: **"car skins are vs_2_0 ... the vertex shader fails"**) | Wine 12.0-rc1 still has `hlsl_fixme "Loops with user-defined limiter int uniform"` (`hlsl_codegen.c:11710`). Dry run against our source: **0007 applies; 0001, 0006, 0012 need porting** (hunks fail). Probable cause of our black track / missing car (not yet proven: needs a race with `WINEDEBUG=err+all,fixme+all`). |
| Launcher looks the GPU up by PCI ID in `GfxDevicePerfs.txt`; Apple GPUs are not listed, it runs `TmForever.exe /bench`, which never completes | per-executable DXVK section `[TmForeverLauncher.exe] d3d9.customVendorId = 10de, d3d9.customDeviceId = 0611` (GeForce 8800 GT, launcher only; the game keeps the real adapter) | Explains our "could not retrieve graphic device performance" and the dead Play button. Our DXVK has `d3d9.customVendorId/DeviceId`; needs a per-exe `dxvk.conf` (Gamey has no file-writing recipe key yet). |
| Pipeline compile stutter | `dxvk.enableAsync = True` and DXVK's state cache (pipelines seen before are recompiled in the background at the next start); D9VK has both | Our DXVK-MacOS (3.x) config has **neither** (`dxvk.enableGraphicsPipelineLibrary` exists but MoltenVK lacks the extension): pipelines compile on first draw. A D9VK/DXVK-1.x-line build would give async + state cache; async can skip draws while compiling ("temporary missing geometry"). |
| Conservative first-run graphics (`config/game-settings.json`) | shader quality "not Nice", post-processing off, water geometry off, anisotropy 0, 6 opponents, 1280x720 | Try in the launcher's Configure/Advanced; our install took the game's own autodetected "Normal". |
| Wine 0016 `winevulkan: batch calls that return nothing`, 0005 fast alertable yield, 0018 immediate queue wait | fewer syscalls per frame | **Apply cleanly** to rc1 (dry run); 0016 should help 32-bit DXVK under FEX (every Vulkan call crosses WoW64). |
| Wine 0013 `wow64cpu: Rosetta far-call return` | fixes the `wow64cpu.dll+0x1239` access violation of Intel Wine under Rosetta | Applies cleanly; relevant to the Intel `wine-12.0-rc1` engine (our open §4), not to native ARM64 + FEX. |
| x87sidecar: TMNF physics need **24-bit x87 precision** | scoped PC24 arithmetic | FEX's x87 is 80-bit/`X87ReducedPrecision` 64-bit; replay validation of physics under FEX is untested (`A01-Race.Replay.gbx` can serve as a test). |

## 10. Work in progress: porting the reference project's HLSL patches to Wine 12.0-rc1 (state when paused)

- Scratch tree: `/Volumes/CoveBuild/Gamey/work/shader-port/` (`a` = pristine rc1 copies of `libs/vkd3d/libs/vkd3d-shader`, `dlls/d3dx9_36/42/43`; `b` = work copy). Syntax check: `/tmp/chk_vkd3d.sh ir.c` (ARM64 PE flags, run from the build dir; recreate from the compile line in `work/wine-12.0-rc1-arm64/logs/53-wine--compile.log` if /tmp was cleared).
- **0007** (d3dx9 legacy flag): applied cleanly in `b` (also adds `wined3d` to d3dx9_42/43 `IMPORTS`); not yet turned into a Gamey patch file.
- **0001** (texm3x3 lowering): the big helper-function hunk applied; renamed `struct vkd3d_shader_instruction *` to `struct vsir_instruction *` in the block; the one remaining compile error is `VSIR_OP_NRM` (no longer exists in rc1: find its replacement). The two rejected dispatch hunks (`ir.c.rej`: local variables in `vsir_program_lower_instructions`, and the TEXM3x3PAD/TEX/VSPEC cases) still need to be applied by hand to rc1's loop (it uses `struct vsir_instruction *ins`, `vsir_program_iterator`).
- **0006** (legacy function targets, 7 of 25 hunks fail in `hlsl.y` and one more file) and **0012** (loop limiter register, 9 of 12 hunks fail in `hlsl_codegen.c`) not started.
- Next steps: finish 0001, port 0006 and 0012, diff `a` vs `b` into Gamey patch files (`recipes/patches/`, `base: wine-12.0-rc1`) plus a feature, rebuild the engine, then one race with `WINEDEBUG=err+all,fixme+all` to confirm. Then the `files:` recipe key (protocol) and the launcher GPU spoof feature. Tasks #1 to #4 track these.

### 10a. Update: shader patches ported and verified in isolation (supersedes the "work in progress" list above)

- **Gamey patches (base `wine-12.0-rc1`, feature `legacy-hlsl`, used by `tmnf-standalone`):**
  `wine-d3dx9-legacy-compiler-flag` (reference 0007), `wine-vkd3d-texm3x3vspec` (reference 0001: rc1 already reads texm3x3pad/tex itself, only `vspec` was missing, so it is a new reader in `d3dbc.c`: R = 2*dot(N,E)/dot(N,N)*N - E from the three pad rows),
  `wine-vkd3d-sm1-loop-limiter-registers` (reference 0012: `rep i#` for loops bounded by an int uniform; limiter registers from i15 down, constant-table entry `D3DXRS_INT4`, redundant loop conditionals removed).
- **Verified with a compile test (`scripts/xarch-probe/hlsltest.c`, built with llvm-mingw, run on both engines):** `vs_2_0` with `for (int i = 0; i < n; i++)` and `uniform int n`:
  engine without the patch: `hr=0x80004001 ... E5017: Aborting due to not yet implemented feature`; engine `1f0ccd8b` with it: `hr=0x00000000`.
- **Not done:** 0006 (legacy function target qualifiers such as `vs_1_1`/`ps_2_0` overloads in `hlsl.y`); texm3x3vspec is compiled but not exercised with a real vspec shader; whether this removes the black track / missing car in a race is still to be confirmed with `WINEDEBUG=err+all,fixme+all`.

### 11. DXVK 3.x fixed-function black on MoltenVK → mtld3d (Direct3D 9 straight to Metal)

- **Symptom (2026-12-09):** with DXVK-MacOS macos.3/.4/.5 (DXVK and MoltenVK together) every lit draw of TrackMania Nations Forever (track, car, flags) is black; sky and UI draw. Wine's own wined3d draws the same race correctly, so game, Wine's HLSL compiler and our vkd3d patches are fine. `MVK_CONFIG_FAST_MATH_ENABLED=0`, `d3d9.floatEmulation=False` and the older DXVK/MoltenVK pair change nothing; DXVK debug log has no errors. The game's own shaders are tiny (1 VS, 8 PS); nearly everything uses DXVK 3.x's precompiled fixed-function uber shader. Not fixed, side-stepped.
- **mtld3d v0.18.1 (athei/mtld3d, zlib)** translates D3D9 (fixed-function incl. lighting, SM1–3) straight to Metal, with a shader/pipeline cache and async builds. It runs on an **unmodified-ABI arm64 Wine 12.0-rc1 + FEX + WoW64** once winemac provides what it expects; the 32-bit i686 PE → aarch64 `mtld3d.so` unix call needed nothing extra.
- **What Wine 12.0-rc1 lacks for it** (patch `wine-winemac-functions-table`, feature `metal-d3d-host`): (1) a global `macdrv_functions` table (get_win_data/release_win_data with a record of window, content view and client view, get_cocoa_window, metal device/view create/layer/release, OnMainThread), made reachable with `dlopen(RTLD_NOLOAD|RTLD_GLOBAL)` of winemac.so; (2) the public `get_win_data` must create the client surface when the window has none; (3) `WineContentView` needs the ivar `d3dmetal_client_surface` (the win32u client surface the view shows) so the translator can call win32u's `client_surface_present` after a window resize; without it rendering stops at the first resize.
- **Pitfall:** do not message the cocoa view from `client_surface_destroy`; `detach` has already disposed it (SIGSEGV in `objc_msgSend` on the main thread).
- **Result:** lit track, car and flags; window resize works; `MTL_HUD_ENABLED=1` shows the Metal HUD with an mtld3d row. 38 fps in a race at 1728x1117 with GPU time 0.85 ms and frame interval 25 ms: the limit is the emulated x86 CPU, not the GPU. HDR defaults to on in mtld3d; for an SDR game use `color.hdr.enable=false` (`MTLD3D_CONFIG`).

### 12. TrackMania under FEX: software x87 and the game's software OpenAL (profile, 2026-12-09)

- **Method (reusable).** `sample <pid> 5` of the running game gives only unnamed JIT addresses. With `FEX_BLOCKJITNAMING=1 FEX_GLOBALJITNAMING=1` FEX writes `/tmp/perf-<pid>.map` (start, size, name; guest blocks are named `module+offset`, e.g. `tmforever.exe+0x1becf9`). Resolve each sample address into that map; the remaining hot addresses lie in `libwow64fex.dll` itself (find it with `vmmap <pid>`), which carries DWARF: `llvm-symbolizer --obj=libwow64fex.dll 0x180000000+RVA` names the function. `FEXCore::CPU::OpHandlers<(IROps)N>::handle` N maps to names through the order of the IR op-name strings in the DLL (`strings`, `Dummy` is index 0).
- **Finding 1 – x87.** In a race ~60% of the main thread sat in `OpHandlers` for `F80Add/F80Sub/F80Mul/F80SCALE/F80CVT`: FEX emulates every x87 operation in 80-bit software. GPU time was 1–3 ms of a 25 ms frame. `FEX_X87REDUCEDPRECISION=1` (feature option `fex-tuning:reduced-x87`) moves it to host doubles: **59 → 100–200+ fps** at 3456×2234. Precision caveat: the game's physics may deviate; check handling and replays.
- **Finding 2 – the game's OpenAL.** `OpenAL32.dll` is a router in front of Creative's "Generic Software" `wrap_oal.dll`, which mixes all 3D sounds in software on its own thread (~86% of a core under FEX with software x87). It made the audio crackle in races and cost 39 → 59 fps. With reduced x87 the mixer is cheap and the crackle is gone (audio clean, 100–300 fps). `wrap_oal.dll` can be disabled with `WINEDLLOVERRIDES=wrap_oal=d` for an A/B test (the launcher imports `OpenAL32.dll`, so that one must stay).
- **Finding 3 – `Sleep()` in the main loop.** Before the fix ~37% of the main thread's samples were `NtDelayExecution` (a `Sleep` through wineserver); not yet understood, may be frame pacing.
- **Not the cause:** the GPU, mtld3d's draw path (~700 draws per frame cost little), hardware TSO (tested on, no separate measurement yet), software memory ordering.

### 12a. Full-game profile after reduced-x87 (15 windows of 5 s, menus, loading, race; 100–300 fps)

Taken with `scripts/fex-profile/fex-profile.py` (self time per frame, game symbols from `TmForever.map`).
- **Race:** the main thread runs only ~15% of the time; mtld3d's encoder/submit threads are near idle, so the frame rate is now bounded by the display/pacing, not by CPU. What is left of the game's own time is dominated by the MSVC CRT's FP control wrapper: `__ctrlfp` (29%) and `__load_CW` (16%) in one window, `__ctrandisp2`/`__trandisp1` (sin/cos dispatch) in others, then `CFuncEnvelope::GetValue`, `CLoadGeomDynaSprite::LoadSprite`, particle and radix-sort code. Each transcendental call sets and restores the x87 control word (FLDCW/FNSTCW); FEX has to mirror that into the host FPCR, which is a candidate for a FEX report (a cheaper FLDCW when the rounding mode does not change).
- **Loading a track:** `CClassicCrypto_BlowFish::DoBlock` (pack decryption), `_inflate_fast`, `CPlugBitmap::ComputeMipMapLevel` (the game builds mip maps on the CPU), `__load_CW` (43% in one window), `d3dx9_30` — all emulated x86; nothing to fix cheaply in Wine, a shader/texture cache does not help here.
- **Menu / launcher:** idle (the audio thread of the game's DirectSound path shows as `dsound.dll+0xd9d0`, a wait loop).
- `FEXCore` natives that remain: `softfloat_roundPackToF64` (a few samples), i.e. reduced x87 removed almost all of the F80 software cost.
