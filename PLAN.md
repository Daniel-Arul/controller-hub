# Controller Hub: build plan

A Windows 10 app that pairs your controllers without PIN prompts, shows them live, sets up Dolphin for each game, and disconnects everything when it closes.

"Verified" below means checked on this PC or in Dolphin 2606's source. "To prove" means it needs a hardware test, which is what Phase 0 is for.

## 1. How it will work

1. Open the app. It starts looking for controllers.
2. Put a controller in pairing mode (red sync button on a Wii Remote, the pairing button on other pads).
3. The app pairs it, answers any PIN request itself, and gives it a player slot.
4. The controller appears on screen with live buttons, sticks, triggers and motion.
5. The app writes Dolphin profiles for every game in the library, using the current player slots.
6. Start a game from the app or from Dolphin. Dolphin loads that game's profile.
7. Close the app. Every controller it manages is disconnected.

Next time, a paired controller should reconnect with a button press, with no pairing mode needed.

## 2. Tech stack

| Part | Choice | Why |
|---|---|---|
| Language and runtime | C# on .NET 10, x64 | The .NET 10 desktop runtime is already installed. Only the SDK is missing. |
| UI | WPF (XAML) | Native, good at gradients, gloss and animation. WebView2 was not detected here, which counts against web-based UI. |
| UI structure | MVVM with CommunityToolkit.Mvvm | Keeps screens separate from Bluetooth code. |
| Bluetooth | Win32 Bluetooth API (`bthprops.cpl`) through CsWin32 | Lets the app send the PIN as raw bytes. |
| Gamepad input | SDL3 through the `ppy.SDL3-CS` package | Dolphin 2606 uses SDL 3.4.4, so controller names and button names should match. |
| Wii Remote input | Small built-in HID reader (`hid.dll`) | SDL's own Wii driver is off by default. |
| Dolphin setup | Plain INI files | Dolphin supports per-game controller profiles natively. |
| Tests | xUnit | Covers INI merging, profile generation and Wii Remote report parsing. |

**To install:** the .NET 10 SDK, from Microsoft. No Visual Studio, driver or administrator service is planned.

## 3. Components

```
ControllerHub.App         WPF screens, theme, player slots
ControllerHub.Bluetooth   search, pair, answer PINs, disconnect
ControllerHub.Input       SDL3 gamepads and Wii Remote reader
ControllerHub.Dolphin     game list, profile generator, INI merge, launcher
ControllerHub.Watchdog    disconnects controllers if the app crashes
ControllerHub.Tests
```

### Pairing
- Search in short bursts and accept only known controller names: `Nintendo RVL-CNT-01`, `Nintendo RVL-CNT-01-TR`, `Pro Controller`, `Joy-Con (L)/(R)` and 8BitDo names. It never touches headphones or other devices.
- **Wii Remotes:** register a pairing callback and answer with this PC's Bluetooth address as six raw bytes. Then enable the HID service straight away, which the remote needs in order to remember the PC.
  - Verified: four of this PC's six address bytes are not typeable characters, so the Windows PIN box cannot work.
- **Pro Controller and 8BitDo:** same callback, confirming automatically. These don't use a PIN.
- Searching can interrupt Bluetooth audio, so it stops after two quiet minutes and whenever a game is running. An **Add controller** button restarts it.

### Live view
- Similar to hardwaretester.com/gamepad: a drawing of the controller that lights up, plus raw button and axis values, stick range, battery where available, and a rumble test.
- The app stops reading controllers while a game runs, so it and Dolphin don't both control the same device. It still shows which ones are connected.

### Dolphin setup
- Write profiles to `Config\Profiles\GCPad\ControllerHub\` and `Config\Profiles\Wiimote\ControllerHub\`.
- Point each game at them in `GameSettings\<GameID>.ini`, under `[Controls]` only:

```ini
[Controls]
PadType0 = 6
PadProfile1 = ControllerHub/GP7E01-P1
; Wii game, player using a real Wii Remote:
WiimoteSource0 = 2
; Wii game, player using a gamepad as an emulated Wii Remote:
WiimoteSource1 = 1
WiimoteProfile2 = ControllerHub/ST7E01-P2
```

- **Real Wii Remote rule:** in every Wii game, if a player slot has a real Wii Remote connected, the app sets that slot to **Real Wii Remote** in Dolphin (`WiimoteSource = 2`). It never emulates a Wii Remote for that player. A gamepad is used as an emulated Wii Remote (`WiimoteSource = 1`) only in slots without a real one, and empty slots are set to None (`0`).
- Dolphin decides which real remote gets which "Real" slot, so the app gives real remotes the first player slots and gamepads the ones after.
- Verified: Dolphin reads these when a game starts. The app can write them for every game in advance and doesn't need to detect which one you opened.
- Verified: you have cheat settings in the files for Mario Party 6, Mario Party 7, Fortune Street and New Super Mario Bros. Wii. The app must merge its section in, keep everything else unchanged, and back up each file first.
- Your global controller settings are left alone. A **Restore** button removes everything the app added.
- Slot changes made during a game apply the next time a game starts.
- Launching from the app also turns off Dolphin's Continuous Scanning for that session, without editing your settings.

### Disconnecting on close
- Drop each controller's Bluetooth link but keep the pairing.
- If a game is running, ask before closing.
- The watchdog does the same job if the app crashes or is killed.
- **Limit:** Windows still accepts paired controllers after the app closes, so pressing a button can reconnect one. An optional **Forget on close** setting prevents that, but you'd have to pair again every time.

## 4. Controls

### GameCube games
Applies to Mario Party 4 (both copies), Mario Party 6, Mario Party 7 and Paper Mario: The Thousand-Year Door.

| GameCube | Pro Controller / 8BitDo in Switch mode | Dolphin input name |
|---|---|---|
| A / B / X / Y | A / B / X / Y (matched by label) | `Button E` / `Button S` / `Button N` / `Button W` |
| Z | R | `Shoulder R` |
| L / R | ZL / ZR | `Trigger L` / `Trigger R` |
| Start | + | `Start` |
| Control Stick | Left stick | `Left X/Y` |
| C-Stick | Right stick | `Right X/Y` |
| D-pad | D-pad | `Pad N/S/W/E` |
| Rumble | Rumble | `Motor` |

This matches your existing `switch pro` profile, and adds rumble. ZL and ZR are on/off buttons, so they can't do a GameCube trigger's half-press.

### Wii games
The sources list only the Wii Remote, with or without a Nunchuk, for these games. None lists GameCube or Classic Controller support. A Pro Controller therefore has to act as an emulated Wii Remote.

| Game | Players | Default | Pro Controller / 8BitDo |
|---|---|---|---|
| Fortune Street (`ST7E01`) | Up to 4 | Pro Controller or real Wii Remote | Yes, starting from your existing `fortune street` profile |
| New Super Mario Bros. Wii (`SMNE01`) | 1–4 | Real Wii Remote held sideways, or Pro Controller | Yes, mapping below |
| Super Mario Galaxy (`RMGE01`) | 1–2 | Real Wii Remote + Nunchuk; player 2 needs only a remote | Yes for player 1 when no real Wii Remote is connected. Points with gyro, or the right stick without one |
| Wii Sports (`SP2E01`) | Up to 4 | Real Wii Remote; boxing also uses a Nunchuk | Not in the first version |
| Wii Sports Resort (`SP2E01`, same disc) | 1–4 | Real Wii Remote with MotionPlus (**required**); archery also uses a Nunchuk | Not in the first version |

**A connected real Wii Remote always takes priority.** Dolphin uses it as a "Real Wii Remote", with no button mapping, in every Wii game above. Pointer games such as Galaxy also need a powered sensor bar.

**Proposed Pro Controller mappings.** The research didn't confirm full button lists for these games, so these are starting points to check in Phase 3.

| New Super Mario Bros. Wii | Wii Remote (sideways) | Pro Controller |
|---|---|---|
| Move | D-pad | D-pad or left stick |
| Jump | 2 | B |
| Run / fireball | 1 | Y |
| Spin jump / pick up | Shake | R or ZR |
| Bubble | A | A |
| Pause | + | + |

| Super Mario Galaxy | Wii Remote + Nunchuk | Gamepad |
|---|---|---|
| Move | Nunchuk stick | Left stick |
| Jump / confirm | A | A |
| Spin | Shake | X or Y |
| Crouch | Z | ZL |
| Centre camera | C | L |
| Pointer | Point at screen | Gyro, or right stick (see below) |
| Recentre pointer | Not needed | Click right stick (gyro only) |
| Shoot Star Bits | B | ZR |

**How the app picks Galaxy's pointer for player 1:**

| Order | Connected controller | Pointer |
|---|---|---|
| 1 | Real Wii Remote | The remote's own pointer, as "Real Wii Remote" |
| 2 | Switch Pro Controller, or a pad in Switch mode | Gyroscope |
| 3 | DInput pad that reports a gyroscope | Gyroscope |
| 4 | Anything else, including a DInput pad with no gyroscope available | Right stick |

- Gyro pointing uses Dolphin's motion pointer (`IMUIR`), fed by the pad's `Gyro` and `Accel` inputs. The right-stick mapping is left out in that case so the two don't fight.
- **Your 8BitDo SN30 Pro+:** Dolphin's SDL version doesn't include it in the list of 8BitDo pads it handles directly in DInput mode, so its gyro probably won't be available there. Use Switch mode for gyro. The app checks what the pad reports and shows which pointer it chose.

### Game-specific notes
- **Mario Party 6 and 7:** some minigames use the GameCube microphone. Without one, the R button opens a command menu. Here that's ZR.
- **Mario Party 7, 8-player mode:** two people share each pad, one using L + Control Stick and the other R + C-Stick. That becomes ZL + left stick and ZR + right stick.
- **Mario Party 4 DX:** it has its own game ID (`GMPDX2`), so it gets its own settings. I couldn't confirm whether the mod changes any controls.
- **Windows remembers five Wii Remotes, but only one is a newer `-TR` model.** Those normally have MotionPlus built in. The others would need the add-on for Wii Sports Resort.

Main sources: [Mario Party 4](https://almarsguides.com/retro/walkthroughs/gamecube/games/marioparty4/misc/controls/), [Mario Party 6](https://almarsguides.com/retro/walkthroughs/gamecube/games/marioparty6/misc/controls/), [Mario Party 7](https://www.mariowiki.com/Mario_Party_7), [Paper Mario](https://almarsguides.com/retro/walkthroughs/gamecube/games/papermariotyd/misc/controls/), [Fortune Street](https://www.mariowiki.com/Fortune_Street), [New Super Mario Bros. Wii](https://www.mariowiki.com/New_Super_Mario_Bros._Wii), [Super Mario Galaxy](https://www.mariowiki.com/Super_Mario_Galaxy), [Wii Sports](https://en.wikipedia.org/wiki/Wii_Sports), [Wii Sports Resort](https://en.wikipedia.org/wiki/Wii_Sports_Resort)

## 5. Look and feel

Wii U-inspired, made with original artwork and no Nintendo assets.

- **Frutiger Aero:** white-to-pale-blue gradients, glossy cyan buttons, glass panels, soft reflections, gentle bubbles.
- **Technozen:** plenty of white space, thin grey lines, rounded square tiles, calm motion, one accent colour.
- **Colours:** white `#FFFFFF`, mist `#EAF3F7`, cyan `#009AC7`, leaf green `#8CC63F`, text `#4A5560`.
- **Font:** M PLUS Rounded 1c (open licence), with Segoe UI as fallback.
- **Screens:** Controllers (four player tiles), Live view, Games (tile grid with an "is this ready to play?" status), Settings.

## 6. Build process

| Phase | Work | Finished when |
|---|---|---|
| 0. Prove it | Small console tool testing the five risks below | Each has a pass or a chosen fallback |
| 1. Pairing | Search, pair, reconnect, disconnect, watchdog | Every controller pairs from the app and drops on close |
| 2. Input | SDL and Wii Remote readers, player slots | Every button shows correctly for each controller |
| 3. Dolphin | Game list, profiles, INI merge, backup, launcher | Every game starts with working controls and cheats intact |
| 4. Interface | Theme, controller drawings, all screens | You can do everything without Windows settings |
| 5. Finish | Crash and sleep/wake tests, single-folder build, shortcut | A full evening of play with no manual fixes |

I'd write the code; the pace depends mostly on you testing with real controllers, since I can't press their buttons.

### Phase 0 risks

| To prove | If it fails |
|---|---|
| Windows 10 hands the Wii Remote PIN request to the app instead of showing its own prompt | Use the older call Dolphin's Sync uses. If that fails too, use a Mayflash DolphinBar for Wii Remotes |
| A synced Wii Remote reconnects with a button press | Re-pair automatically when the remote is put in sync mode |
| Controllers can be disconnected without unpairing or administrator rights | Use Forget on close |
| Two pads with the same name keep the same order in the app and in Dolphin | Ask each player to press A before launch, or feed Dolphin through its DSU input, which has fixed slots but no rumble |
| Gyro is reported by the Pro Controller, and by the 8BitDo in each mode | Use the right stick for that pad |

Already settled: Wii Sports and Wii Sports Resort are a single game on your disc (`SP2E01`), so they share one settings file.

The matching-names risk matters for you: in Switch mode, the 8BitDo probably identifies itself as a `Nintendo Switch Pro Controller`, the same as your real one.

## 7. Not in the first version
- Newer Xbox controllers, which use a different type of Bluetooth pairing
- GameCube microphone emulation
- Changing controls in the middle of a game
