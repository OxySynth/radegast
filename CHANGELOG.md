# Changelog — fork changes on top of Veles 3.0.0-beta.8

This fork (`OxySynth/radegast`, branch `local/firestorm-chatlog`) carries
local maintenance commits on top of upstream tag `Veles/3.0.0-beta.8`.
Everything upstream of that tag is unchanged; listed below are only this
fork's commits (newest first). See `README.md` for the upstream project
description.

The upstreamable fixes below are also maintained on branch
`pr/upstream-fixes`, rebased onto current upstream `master` as
per-topic commits (excluding local-only items), ready to be pulled as a
cross-fork PR or cherry-picked selectively:
https://github.com/cinderblocks/radegast/compare/master...OxySynth:pr/upstream-fixes?expand=1

## GitHub issue fixes (#192, #227, #235, #236, #136, #156, #125, #118)

Commit `944c08b5`, plus cherry-picks `a43d09df` (#249) and `43ad5a83`
(AutoSit tab) from upstream master.

- **#249 Auto-relog after manual logout** (cherry-pick of upstream
  `cf5f6ecd`): the reconnect countdown window now cancels on any close,
  and the main window closes a lingering reconnect window on
  logout/force-close — previously an orphaned countdown could fire an
  untracked login after manual logout.
- **#236 JAWS Appearance tab**: attachment/clothing/body-part rows now
  announce item name, worn/attached state, and slot/attach point.
- **#235 First-letter navigation**: type-ahead (800 ms buffer, cycle on
  repeated letter, prefix narrowing) for the Objects list and inventory
  search results; inventory-tree type-ahead fixed to jump to the *next*
  match and scroll before focusing.
- **#136 Land settings**: `Ctrl+Shift+1` opens Land Profile in Veles;
  remaining accessible-name gaps on Land/Estate panels closed.
- **#234 Shortcuts**: Alt+8 opens the Media window (Alt+1–7 already in
  beta.8; Alt+9 intentionally unbound — no Voice tab).
- **#227 JAWS letter-by-letter in text boxes**: interim caret echo —
  Avalonia 12.2's `TextBoxAutomationPeer` lacks `TextPattern`, so Veles
  speaks caret movement itself through the screen-reader backend
  (character/word/line/removed-character, with explicit names like
  “cap B”/“space”), gated on the master screen-reader announce setting.
  New `Core/CaretEcho.cs` with unit tests; `AnnouncementKind.CaretEcho`
  added to the plugin API.
- **#156 AutoSit improvements**: multiple saved targets in Core
  (`AutoSitPreferences.Primitives/PrimitiveNames`, settings-compatible
  with the legacy single-target shape), `ToggleEnabled()` API plus
  `Ctrl+Alt+S` hotkey, Automation plugin commands
  `autosit add|remove|list|toggle`, multi-target settings panel, and
  delegation of the plugin's AutoSit to the shared Core state (with
  one-time migration of old plugin-local settings).
- **#125 Attach delays**: `@attachallover` attachments are grouped by
  attach point and attached in parallel across points (bounded
  concurrency, sequential within a point, per-item failures tolerated).
- **#118 Adult access level**: the access-level handler now verifies the
  server-reported level against the requested one (clamping is reported
  honestly) and guards the caps call against exceptions.
- **#192 Auto-reconnect**: root-caused the Legacy reconnect dialog
  counting past zero (timer never stopped, `Close()` skipped on throw)
  and fixed it; Veles reconnect gains a timer-leak fix, an attempt
  watchdog (90 s without login status → reset and retry), and exception
  guards. Both clients gain a simulator-silence watchdog: stamp
  SimStats/StartPingCheck packets and, after 180 s of silence while
  still reported connected (arming only after a packet was observed),
  force LibreMetaverse's network-timeout shutdown so disconnect is
  actually reported and auto-reconnect can start — this covers the
  LibreMetaverse caps-teardown stall behind “disconnect never reported”.
  Legacy-side edits are uncompiled here (net481 does not build on
  Linux) and mirror the Veles implementation.
- Already fixed upstream and verified present in this tree: #148
  (finalizer-marshal crash), #192 MFA-in-reconnect, and the COF
  re-initialization leak fix related to #125.
- Not applicable to Veles: #56 (Legacy/Mono GDI+ rendering fault);
  #19’s fix is in LibreMetaverse, referenced here at v3.5.1.

## RLV null-guard

Commit `01d60997`: `StateManager.SetSitting` null-guards RLV. RLV is only
assigned after async COF initialization completes, which never happens
on some OpenSim grids; sit/unsit/walk-to crashed with a
NullReferenceException in that window.

## Legacy parity batch (WinForms Radegast → Veles)

Commit `f8558143`, from a systematic audit of the Legacy WinForms client
against Veles:

- Chat commands `//follow //go //face //find //sit //unsit //tp
  //siminfo //pause` registered in Veles (`Core/LegacyCommands.cs`) —
  previously only `//help`/`//status` existed, so the rest leaked to
  the simulator as literal chat. `//find` heading uses `Atan2` (the
  legacy math reported “East” for due-west targets).
- Wired up dead preferences: L$ transaction notifications
  (`MoneyBalanceReply`), friend online/offline notification gating +
  highlight, IM auto-response sender, `im_ding_all`, `group_im_sound`
  gating, muted-sender IM suppression, `show_script_errors` filter.
- Menu items: Set Home To Here, Stop All Animations, Set Access Level
  PG/M/A with checked state, Help accessibility guide + check for
  updates, Tools ▸ Media (hosts the previously unreachable Media
  panel), Teleport-To for avatars and prims, Region Restart with
  confirmation, Shift+Enter whisper in detached chat, Plugin Manager
  “Load…” picker.
- Rendering/content: AvatarViewer on the CPU software viewport
  (`VELES_SOFTWARE_VIEWPORT=1`), HUD flexi animation, animation upload
  rejects `.bvh` instead of uploading raw bytes, TextureViewer
  PNG/JPG/BMP save + Copy UUID with reported errors.
- Plugins: Automation PseudoHome drift-watch timer fixed (it stopped
  permanently after reaching home); Ollama chatbot honours the resident
  mute list; new `Veles.Plugin.SimpleBuilder` plugin creating basic
  prims (`buildprim` command + window), porting the create half of the
  Legacy plugin.
- Verified in-world against a public OpenSim grid with a headless
  harness driving the real instance: all of the above commands plus
  buildprim rez/take-back pass.

## Firestorm chat-log plugin

Commits `3466b1b7` … `29f7b313`: new local plugin
(`plugins/Veles.Plugin.FirestormChatLog`) mirroring nearby-chat and IM
logging to Firestorm’s log directory/format and importing Firestorm
history into Veles’ own logs (idempotent), with `//fslogs` for status
and manual re-import. Includes fixes for legacy/dotless name matching,
group-chat file consolidation, deferring outgoing IMs until the partner
name resolves, and related diagnostics.

## Chat history performance

Commits `7a88dd9c`, `ab43194d`: `ChatLogger.ReadHistoryChunk` caches
parsed messages (was re-reading/re-scanning the whole log per chunk —
O(n²) on large imported histories); Chat/IM panels only auto-load
history on an actual upward scroll.

## Linux rendering fallbacks

Commits `2389ba7f`, `09ce9580`, `28c396a3`:

- `VELES_FORCE_VULKAN=1` opts into Avalonia’s Vulkan backend on X11
  (needed for 3D viewport GPU interop; off by default because it
  presents black over xrdp/llvmpipe).
- Software single-object viewport (`VELES_SOFTWARE_VIEWPORT=1`):
  CPU/Skia renderer for the Prim/HUD viewers when no Vulkan compositor
  is available, with orbit/zoom and face-touch picking.
