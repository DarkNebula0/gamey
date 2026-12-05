# Seeing D3DMetal's full Metal compiler errors

D3DMetal (Apple's Game Porting Toolkit) writes to the macOS unified log, subsystem `D3DMetal`, never to Wine's output.
When a shader fails it logs `Failed to compile stage %s - error:%u, %s`. The last `%s` is the Metal compiler's
own text, but D3DMetal marks it private, so macOS shows `<private>`. `gamey gpu-log` tells you when that happens.

macOS removes private text **when the message is written**, so old log entries stay `<private>` forever.
After every change below, run the game again.

Before a test run, rename D3DMetal's shader cache (don't delete it) so failing shaders are compiled, and logged, again:

```sh
C="$(getconf DARWIN_USER_CACHE_DIR)d3dm/Overwatch.exe"; [ -d "$C/shaders.cache" ] && mv "$C/shaders.cache" "$C/shaders.cache.bak-$(date +%s)"
```

## 1. No system change: mirror the log to stderr
```sh
gamey start <bottle> Overwatch.exe --env OS_ACTIVITY_DT_MODE=1
```
With this variable set, os_log also writes each message to the process's stderr (as when running under Xcode), which
ends up in the start log. Search it for `Failed to compile stage`. Whether the private part shows up this way
needs to be tested.

## 2. Per-subsystem plist (try first)
```sh
sudo mkdir -p /Library/Preferences/Logging/Subsystems
sudo cp docs/macos-logging/D3DMetal.plist /Library/Preferences/Logging/Subsystems/D3DMetal.plist
sudo chmod 644 /Library/Preferences/Logging/Subsystems/D3DMetal.plist
sudo killall -HUP logd    # optional; logd re-reads its config by itself
```
Run the game in DX12, then run `gamey gpu-log --last 10m`. Lines like `compiler: …` mean it worked.
Undo: `sudo rm /Library/Preferences/Logging/Subsystems/D3DMetal.plist`.

## 3. Configuration profile (if step 2 still shows `<private>`)
Recent macOS versions honour `Enable-Private-Data` reliably only from a profile:
```sh
open docs/macos-logging/D3DMetal-logging.mobileconfig
```
Then approve it in **System Settings → General → Device Management**. It covers the `D3DMetal` subsystem only.
Undo: remove "Gamey: D3DMetal private log data" in the same place.

## 4. If the text is there but cut off
One os_log message holds only about 1 KB of arguments. If the compiler text is cut off at that size, the limit is in
D3DMetal's own logging call and no macOS setting changes it. `gamey gpu-log --raw` prints every distinct message in
full, with its length, so you can see where it was cut. Other ways to get the full text:
- `MTL_DEBUG_LAYER=1 MTL_SHADER_VALIDATION=1` together with `OS_ACTIVITY_DT_MODE=1` (Metal's own messages go to stderr)
- frame capture: `D3DM_DXIL_PROCESS_DEBUG_INFORMATION=1 MTL_CAPTURE_ENABLED=1`, then capture a frame in Xcode

## 5. The pipeline shim (feature `d3dmetal-pso-fix`) and debug tags
A small Mac library in front of D3DMetal (`recipes/features/d3dmetal-pso-fix.yml`). The repair is the option `fix`
(D3DMetal gets a repaired copy of pipelines whose blend reads a second shader output the shader doesn't write; the
missing output is treated as 1). Switch it on for one bottle:
`gamey bottle feature add <bottle> d3dmetal-pso-fix --option fix`. By itself it only writes `shim active` and a
`summary` to `<bottle>/logs/d3dm-pso-<pid>.log`. Its other options: `no-aliasing` (every placed resource gets its own
memory; fixed the black scene with FSR 2.2, costs ~3 GB) and `timestamps` (a real GPU timer, e.g. for Dynamic Render
Scale). Try one for a single run with `gamey start <bottle> --try d3dmetal-pso-fix:no-aliasing`. Background:
[d3dmetal-pso-fix.md](d3dmetal-pso-fix.md). Everything else is a **debug tag** (`gamey debug list <bottle>`):

| Tag | Kind | Does |
|---|---|---|
| `pipelines` | log | each distinct pipeline with dual-source blending or an error (blend state, pixel shader outputs, repaired?) |
| `caps` | log | what D3DMetal reports in `CheckFeatureSupport` (16-bit, wave lanes, shader model) |
| `compute` | log | every compute shader: time, shader model, numthreads, wave size, feature flags, FSR names |
| `dump-shaders` | log | compute shaders as files in `<bottle>/logs/d3dm-pso-shaders/` |
| `fix-zero` | flag | repair with the missing output as 0 (only for comparing) |
| `timestamps-unsupported` | flag | the game is told there is no GPU timer, to compare with the `timestamps` option |
| `gpu-capture` | log | record a `.gputrace` for Xcode on demand: `gamey gpu-capture <bottle> [--in 20] [--name black]` (uses the older Metal backend) |
| `queries` / `viewports` | log | GPU timer (frequency, measured GPU times) / render sizes over time |
| `caps-no-fp16` / `caps-wave32` / `caps-sm65` | flag | report less to the game (no 16-bit / 32 lanes / SM 6.5) |
| `metal:d3dmetal-stderr` | log | D3DMetal's messages also in the start log (`OS_ACTIVITY_DT_MODE`) |
| `metal:metal-validation` | log | Metal API and shader validation |
| `metal:mtl4-off`, `nan-to-zero`, `inf-to-nan`, `vendor-intel` | flag | D3DMetal switches for comparing |

For one run: `gamey start <bottle> --debug caps,compute`. To keep it on: `gamey bottle debug on <bottle> caps`.
Read it with `gamey gpu-log --bottle <bottle>`. The switches only ever report less than D3DMetal can, and the game's own
memory is never written.
