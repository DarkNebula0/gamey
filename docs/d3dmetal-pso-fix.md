# D3DMetal pipeline shim (`d3dmetal-pso-fix`)

The feature `recipes/features/d3dmetal-pso-fix.yml` builds a small Mac library (inline C, `native:`) and loads it in
front of Apple's D3DMetal. This page holds the background that used to sit in the recipe's header.

```
D3DMetal pipeline shim
Apple's D3DMetal (GPTK 4.0b3 and b4) refuses some DirectX 12 pipelines that
Windows accepts ("Unable to force-enable dual-source blending") and
then draws nothing with them. In Overwatch 2 these are light/fog passes
whose blend reads a second pixel-shader output (SRC1) that the shader
doesn't write. This feature puts a small Mac library in front of
D3DMetal that looks at every pipeline the game creates.

Without an option it only watches and writes a short summary to
<bottle>/logs/d3dm-pso-<pid>.log. More only with debug tags (below):
  gamey start <bottle> --debug pipelines,caps,compute     (one run)
  gamey bottle debug on <bottle> pipelines                (keep it on)
Read it with:  gamey gpu-log --bottle <bottle>

Option "fix": D3DMetal gets a repaired COPY of exactly those pipelines,
with the missing output treated as 1 (nothing gets attenuated: SRC1 →
ONE, INV_SRC1 → ZERO). The game's own memory is never written.

Option "no-aliasing": every placed resource gets its own memory instead
of sharing a D3D12 heap with others. D3DMetal 4.0b3 doesn't keep the use
of overlapping (aliased) resources apart; in Overwatch 2 that made the
3D scene black with AMD FSR 2.2. Costs memory (OW2: about 3 GB).

Option "timestamps": D3DMetal 4.0b3 reports a GPU timer of 60 Hz and
never fills timestamp queries, so games measure GPU time from garbage
(in Overwatch 2 that breaks Dynamic Render Scale with FSR 2.2). With
this option the shim answers with a real clock (1 GHz, calibration in
Wine's QueryPerformanceCounter units) and fills the queries with times
whose spacing is the measured GPU time of earlier submissions.

Debug tags (log): pipelines, caps (what D3DMetal reports in
CheckFeatureSupport), compute (every compute shader: wave size, 16-bit,
FSR names), dump-shaders (compute shaders as files), queries (GPU timer:
frequency, query heaps, measured GPU times, what the game reads),
viewports (render sizes over time), gpu-capture (record a .gputrace
for Xcode on demand: gamey gpu-capture <bottle> [--in seconds]).
Debug tags (flag, for comparing): fix-zero, caps-no-fp16, caps-wave32,
caps-sm65 (report less to the game, e.g. so FSR 2 picks other shaders),
timestamps-unsupported (the game is told there is no GPU timer).

Not in any recipe on purpose: switch it on for one bottle only with
  gamey bottle feature add <bottle> d3dmetal-pso-fix [--option fix]
and off again with
  gamey bottle feature remove <bottle> d3dmetal-pso-fix

How it hooks: DYLD_INSERT_LIBRARIES loads the library into the bottle's
Wine processes. When D3DMetal loads, it swaps D3DMetal's pipeline entry
points (the COM vtables the game calls in "Direct" mode, and the
unix-call dispatch tables), found by name; an unknown D3DMetal version
is left alone and the log says so. Apple's files are not changed.
```

Logging and the full list of debug tags: [d3dmetal-logging.md](d3dmetal-logging.md).
