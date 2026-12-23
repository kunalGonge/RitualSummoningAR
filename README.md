# Ritual Summoning AR — PICO OS 6 Mixed Reality (Unity Track B)

An **AR Mixed Reality ritual drawing & cascading card-summoning game** built for **PICO OS 6** (`Unity 6000.6.12f1`, Universal Render Pipeline, `com.bytedance.pico.xr`, and `com.unity.netcode.gameobjects`).

Using **PICO Video See-Through (VST) Passthrough**, **26-joint Hand Tracking (`eye_hand` & skeletal hands)**, and **XR Controllers**, players draw glowing arcane sigils directly onto their real-world floor, browse an interactive floating **3D World-Space Grimoire**, and trigger a **4-tier cascading rarity summon roll** that reveals animated 3D creature/relic cards with particle bursts, shader light pillars, and procedural audio in their physical room.

---

## Core Features Implemented

- **AR Video See-Through Passthrough (`RitualPassthroughController.cs`):** Configures URP `Camera.main` for transparent `RGBA(0,0,0,0)` clear (`allowHDR = false`, `renderPostProcessing = false`) and enables `PXR_Manager.EnableVideoSeeThrough` so the glowing holographic floor ring, strokes, light pillars, and floating 3D cards overlay cleanly on the user's real room (`enable_vst="1"`).
- **Dual Hand Tracking & Controller Input (`RitualHandTracker.cs`, `RitualBrush.cs`, `RitualActionButton.cs`):**
  - Supports native PICO Hand Tracking (`XRHandSubsystem`, `<PicoHandInteraction>`, OpenXR `<HandInteraction>`, `PXR_HandTracking`) with glowing 26-joint hand visualizers and `eye_hand` pinch drawing/UI clicking.
  - Seamlessly supports XR Controllers (`<XRController>` Trigger to draw, `A`/Grip to summon, `B` to clear, Left Thumbstick/`X`/`Y` to flip pages) with exponential moving average hand jitter smoothing and an aim laser ray + reticle.
  - Pooled `LineRenderer` stroke capture (`StrokeRecorder.cs`) with Catmull-Rom smoothing and zero per-frame `Update()` heap allocations.
- **Tutorial vs. Free-Discovery Evaluation (`RitualEvaluator.cs`, `RitualNotebook.cs`):**
  - **Tutorial Phase (First 2 Summons):** Displays `Circle of Calling` and `Triad Spark` templates inside the interactive World-Space Grimoire and evaluates drawn strokes with a `$1`/`$P` template recognizer.
  - **Free-Discovery Phase (Summon 3+):** Hides starter templates permanently; extracts geometric features (stroke count, total length, symmetry, closed loops, bounding box ratio, angular complexity) + deterministic hash similarity against hidden rune archetypes, automatically recording every player-drawn sigil and summoned card into the Grimoire's Discovered pages.
- **Cascading Rarity Container System (`CascadingSummonManager.cs`, `RarityBoxSO.cs`, `SummonCardSO.cs`, `CardSpawner.cs`):**
  - Evaluates isolated ScriptableObject boxes sequentially (`Box_Common -> Box_Rare -> Box_Epic -> Box_Legendary`, with `Box_Legendary` at 100% catch ceiling).
  - Emits step-by-step escalation pulses (**White -> Blue -> Purple -> Gold**) to `RitualVFXController.cs` before spawning the revealed 3D card prefab hovering above the floor circle.
- **Custom URP Shaders & Additive Phase 2 Netcode Sync:**
  - Single-Pass Instanced stereo URP shaders: `GlowingRitualInk.shader`, `RitualLightPillar.shader`, and `RitualFloorDecal.shader`.
  - Additive NGO `2.14.0` sync layer (`NetworkedRitualPlayer.cs`, `NetworkedSummonSync.cs`) ready for multiplayer sessions (`ServerRpc` stroke compression + authoritative cascade `ClientRpc`) while staying inert in standalone single-player MVP mode.

---

## Project Structure

- `Assets/Scenes/RitualSanctuary.unity` — Main AR Passthrough scene enabled in Build Settings & Android Build Profile.
- `Assets/Scripts/Core/` — `RitualStateMachine`, `RitualTypes`, `IBrushStyle`, `DefaultInkBrushSO`, and ScriptableObject Event Channels.
- `Assets/Scripts/Containers/` — `SummonCardSO`, `RarityBoxSO`, `RitualTemplateSO`.
- `Assets/Scripts/VR/` — `RitualPassthroughController`, `RitualHandTracker`, `RitualBrush`, `RitualActionButton`, `RitualNotebook`.
- `Assets/Scripts/Ritual/` — `StrokeRecorder`, `RitualEvaluator`, `CascadingSummonManager`, `CardSpawner`.
- `Assets/Scripts/VFX/` — `RitualVFXController` (floor pulses, light pillar, pooled particles, procedural audio).
- `Assets/Scripts/Network/` — Additive Netcode for GameObjects wrappers (`NetworkedRitualPlayer`, `NetworkedSummonSync`).
- `Assets/Shaders/` — URP VR/AR-safe shaders (`GlowingRitualInk`, `RitualLightPillar`, `RitualFloorDecal`).
- `Assets/ScriptableObjects/`, `Assets/Prefabs/`, `Assets/Materials/`, `Assets/Settings/`, `Packages/`, `ProjectSettings/` — Complete configured Unity 6 project assets.
