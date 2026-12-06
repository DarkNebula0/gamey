# ACE anti-cheat and Arknights: Endfield

Arknights: Endfield (Unity 2021.3, IL2CPP) is protected by two layers, and Wine needs changes for both:

1. **The TenProtect/VMProtect shell ("tpshell")** in front of the game. It looks up `KiUserApcDispatcher` and
   `KiUserCallbackDispatcher` and expects int3 stubs. It also emits multi-byte NOPs (`0F 1F /r`) by the hundred
   thousand, which Rosetta 2 wrongly faults on. → feature `tenprotect-compat`.
2. **Tencent's ACE anti-cheat**, kernel drivers (`ACE-BASE.sys`, since October 2026 `ACE-CORE<version>.sys`) that
   Wine runs in its driver host. They call kernel functions that Wine leaves as stubs. ACE-CORE also checks that
   `DriverInit` is called from a kernel address and that `lsass.exe` runs. It reads CR3, which Rosetta reports as an
   invalid opcode instead of #GP ("driver error 13"). → feature `ace-anticheat`.

Since game version 1.6 the game also checks that its parent process is the official launcher (`Games.exe`). Gamey
starts it through GRYPHLINK's `Launcher.exe`, so this check passes without tricks.

## Where the patches come from

| Group | Patches | Origin |
|---|---|---|
| dw-proton backports | `wine-ntoskrnl-*` (guarded mutex … physical memory ranges), `wine-ntdll-delay-qpc`, `wine-kernel32-kiuser-int3*` | [dw-proton](https://dawn.wine/) (Etaash Mathamsetty, Ziia Shi/mkrsym1, NelloKudo), ported to CrossOver 26.3 by Endfield_FineWine |
| ACE-CORE | `wine-ntoskrnl-ace-core-imports` … `wine-ntoskrnl-io-thread-to-process`, `wine-lsass-stub`, `wine-server-*-kernel-objects` | dw-proton, mary-ext/crossover-wine-endfield and Endfield_FineWine |
| macOS | `wine-ntdll-rosetta-nop-privinstr`, `wine-msync-*`, `wine-winemac-blur-behind-alpha`, `wine-dwmapi-blur-behind-mark` | Endfield_FineWine (stoicswe) |

All of them come from [Endfield_FineWine](https://github.com/stoicswe/Endfield_FineWine) (`patches/x64`), pinned to commit
`8861a18` by URL and sha256. That series is written for CrossOver 26.3's Wine 11.0, the same base as `cx-wine-26.3`.

Gamey changes two things:
- **`wine-ntdll-rosetta-nop-privinstr` is rebased** onto Recall's `wine-ntdll-syscall-log` (feature `game-mode`),
  which edits the same lines of `segv_handler`. That is why it carries `after: wine-ntdll-syscall-log`. FineWine's
  debug `ERR` line for illegal instructions is left out.
- **Left out on purpose:**
  - FineWine's msync alert-fd patch (`stage1-macos/0004`): it is already part of `wine-ntdll-syscall-log`.
  - ACE-CORE `0017`–`0020` (notify routines, cross-process callbacks): tested negative or untested upstream, and the
    game runs without them.
  - `wintrust` (X11 only), the build fixes for FineWine's minimal build, rundll32 (macOS 26 only), the Dock icons.

Known from upstream: about 1 s after start, ACE-CORE's drivers still raise `KeBugCheckEx 0x65636154` ("Tace") from a
watchdog. The services then show as stopped, but the game plays, because ACE's user-mode part runs in its own
process.

## Graphics

Up to 1.6, Endfield offered Vulkan, DirectX 12 and DirectX 11. **Since 1.7.2 it has only Vulkan and DirectX 11**:
`UnityPlayer.dll` no longer contains a D3D12 renderer (no `-force-d3d12`, no `D3D12CreateDevice`), and the launcher's
rendering mode (gear icon → Rendering-Modus) offers only these two. Gamey uses **DirectX 11 → D3DMetal 4 → Metal**.
Vulkan appears greyed out because the bottle has no Vulkan driver (it would need MoltenVK, which FineWine patches heavily).
The game ships NVIDIA's DLSS (`nvngx_dlss.dll`, Streamline `sl.*.dll`), so `metalfx-dlss [nvidia]` stays on.
Whether Apple's MetalFX translation serves DLSS under DirectX 11 is still to be measured.

## Debugging

- `gamey start <bottle> --debug ace-log`: an abort names the missing function (`unimplemented function ntoskrnl.exe.X`).
- `sdklogs/OneChannelLC.log` in the game folder: `Not found matched name` means the launcher parent check failed.
- Rounds are written into the Obsidian note `Gamey/Games/Arknights Endfield/Arknights Endfield.md`.
