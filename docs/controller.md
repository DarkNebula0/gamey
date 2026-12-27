# Controller input (feature `controller`)

Opt-in controller support through [Nokcandu](https://github.com/seastwood/Nokcandu) (GPL-3.0; Gamey doesn't ship or build it).

```yaml
uses:
  - feature: controller
    options: [ds4]          # xbox (default) | ds4 | switchpro, plus open-app
```
or for one bottle: `gamey bottle feature add <bottle> controller --option ds4`

## How it works
Nokcandu has no virtual device. Its helper (`nokcandu-rawmouse.dylib`) is loaded into the game and into Wine's controller driver
(`winedevice.exe`) with `DYLD_INSERT_LIBRARIES` (environment + `HKCU\Environment`), and reads its profile from the folder it was loaded from.
At every `gamey start` Gamey copies the helper from the installed Nokcandu.app (`~/Applications`, `/Applications`, or `GAMEY_NOKCANDU_APP`)
into `<bottle>/nokcandu/` and writes `pad-map` there (`nokpad 1` / `present <type>`). No Nokcandu.app: the start fails and says how to install it.

- A profile compiled by Nokcandu.app can be kept as `<bottle>/nokcandu/pad-map.user`; it replaces the minimal one.
- Remapping and the DualShock 4 / Switch Pro presentation need no running app. Keys/mouse from a controller and rumble do: option `open-app`.
- `~/Library/Application Support/Nokcandu/controller-profiles-off` switches the helper off for the user; the start only warns about it.
- The feature brings the patch `wine-controller-emulation` (Nokcandu's `bus_sdl.c` hooks and virtual-controller core, LGPL-2.1+). It needs an engine built with SDL2.

## Known: Bluetooth audio and a Bluetooth pad
A Bluetooth controller (seen with a Stadia pad over BLE) dropped and reconnected several times a minute, with a button sometimes stuck, while AirPods were connected to the same Mac. It stopped once the AirPods were disconnected. If a pad drops, try wired USB or other audio first.
