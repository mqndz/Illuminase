# Recreate Lumn as a Native Windows Desktop App

## ROLE

You are Claude Code acting as a senior desktop application engineer, UI/UX engineer, graphics programmer, and audio-processing engineer.

I want you to recreate the core functionality and experience of **Lumn**, an ambient lighting application originally designed for Mac.

Reference website:

[https://www.trylumn.xyz/](https://www.trylumn.xyz/)

The goal is **not** to copy proprietary source code, branding, copyrighted assets, or license mechanisms. Instead, independently implement the same general product concept and functionality for **Windows laptops/desktops**.

The finished application should feel like a polished commercial desktop utility rather than a prototype.

---

# 1. UNDERSTAND THE REFERENCE PRODUCT

Before writing code, thoroughly inspect:

[https://www.trylumn.xyz/](https://www.trylumn.xyz/)

Understand the product's:

- visual design
    
- interaction model
    
- controls
    
- animation behaviour
    
- ambient-light effect
    
- music-reactive behaviour
    
- colour-selection behaviour
    
- menu-bar/system-tray behaviour
    
- display configuration
    
- settings architecture
    
- performance expectations
    
- installation experience
    

The reference describes Lumn as an ambient lighting application that:

- creates lighting around the edges of the display
    
- reacts to music
    
- can derive colours from album artwork/screen content
    
- supports manually selected colours
    
- supports gradients
    
- supports animation/music synchronization
    
- allows the user to control glow intensity
    
- allows control over the thickness of the lighting
    
- supports display configuration
    
- operates as a lightweight background utility
    
- has a now-playing experience
    
- is designed to be visually polished and unobtrusive
    

Reference controls include concepts such as:

- Gradient
    
- 2 Colors
    
- Animation
    
- Music Sync
    
- Notch compatibility
    
- Thickness
    
- Glow
    
- Override album color
    
- Primary colour
    
- Secondary colour
    
- Display selection
    

Do not blindly copy the Mac UI. Adapt the interaction model appropriately for Windows.

---

# 2. TARGET PLATFORM

The target is:

## Windows 11

The application must run properly on a normal Windows laptop.

It should support:

- Windows 11
    
- modern x64 laptops
    
- integrated GPUs
    
- dedicated GPUs where available
    
- multiple monitors
    
- different display resolutions
    
- high-DPI displays
    
- 60 Hz, 120 Hz, 144 Hz and higher refresh rates
    

Do NOT build a web application.

Do NOT make the main application dependent on a browser.

This should be a genuine desktop application.

---

# 3. CHOOSE THE BEST TECHNOLOGY STACK

Before implementing anything, evaluate the best architecture.

Strong candidates include:

### Option A

C# + .NET + WinUI 3 + Windows APIs

### Option B

C# + WPF + DirectX/Windows composition APIs

### Option C

Tauri + Rust + WebView frontend

### Option D

C++/Rust graphics layer + desktop UI

Choose the architecture that gives the best combination of:

- performance
    
- low CPU usage
    
- low GPU usage
    
- smooth animations
    
- reliable system-audio capture
    
- Windows integration
    
- multi-monitor support
    
- easy development
    
- maintainability
    
- easy distribution
    

Do not automatically choose Electron.

The application should be lightweight enough to run continuously in the background without noticeably affecting normal laptop usage.

Before implementation, explain your technology choice in `ARCHITECTURE.md`.

---

# 4. CORE APPLICATION CONCEPT

The application should create a virtual ambient-light layer around the user's display.

Conceptually:

```text
┌──────────────────────────────────────────────┐
│ ████████████████████████████████████████████ │
│ ██                                        ██ │
│ ██                                        ██ │
│ ██             USER DISPLAY               ██ │
│ ██                                        ██ │
│ ██                                        ██ │
│ ████████████████████████████████████████████ │
└──────────────────────────────────────────────┘
```

The glow should follow the perimeter of the selected display.

The centre of the screen must remain completely untouched.

The effect should look like light radiating outward from the display rather than a simple coloured border.

Use:

- blur
    
- alpha gradients
    
- falloff
    
- smooth interpolation
    
- optional animation
    
- optional music-reactive movement
    

to produce a premium ambient-light appearance.

---

# 5. DISPLAY OVERLAY

Implement a transparent, click-through overlay.

Requirements:

- transparent background
    
- no visible window chrome
    
- always positioned exactly over the selected display
    
- does not interfere with mouse input
    
- does not interfere with keyboard input
    
- remains synchronized with display resolution
    
- correctly handles DPI scaling
    
- correctly handles monitor changes
    
- correctly handles display orientation
    
- correctly handles fullscreen applications where possible
    
- can be enabled/disabled instantly
    

The overlay should ideally render only the perimeter region rather than unnecessarily rendering the entire screen.

Prioritize performance.

---

# 6. MULTI-MONITOR SUPPORT

The user must be able to select:

- Display 1
    
- Display 2
    
- Display 3
    
- etc.
    

The settings UI should dynamically discover connected monitors.

For every monitor show useful information such as:

```text
Display 1
2560 × 1600
144 Hz
Primary Display
```

Allow:

- selecting one display
    
- optionally applying the effect to all displays
    
- independent settings per display if practical
    

When a monitor is disconnected, gracefully recover without crashing.

---

# 7. COLOUR SYSTEM

Implement a flexible colour engine.

### Manual colour mode

Allow the user to choose:

- primary colour
    
- secondary colour
    

Support:

- RGB
    
- HEX
    
- colour picker
    

### Gradient

Allow:

- single colour
    
- two-colour gradient
    
- adjustable colour balance
    

Example:

```text
Primary:   #7C3AED
Secondary: #06B6D4
```

### Smooth transitions

Never abruptly switch colours.

Use interpolation such as:

```text
currentColour → targetColour
```

with configurable transition speed.

---

# 8. ALBUM ART COLOUR EXTRACTION

Implement automatic colour extraction from currently playing media when possible.

The system should attempt to determine:

- album artwork
    
- dominant colour
    
- secondary colour
    
- optionally accent colour
    

Then use those colours for the ambient lighting.

Example:

```text
Album artwork
      ↓
Image analysis
      ↓
Dominant colours
      ↓
Colour palette
      ↓
Ambient glow
```

Do not require cloud processing.

Prefer local processing.

The user should have an option:

```text
Use album artwork colours
[ ON ]

Override album colours
[ OFF ]
```

If album-art extraction fails, gracefully fall back to the user's configured colours.

---

# 9. MUSIC REACTIVITY

This is one of the most important features.

The lighting should be capable of reacting to music.

Capture **system audio**, not the microphone.

The application should analyse the audio signal locally.

Extract useful information such as:

- amplitude
    
- RMS energy
    
- bass energy
    
- mid-range energy
    
- high-frequency energy
    
- beat intensity
    

Use this information to drive animation.

For example:

```text
Bass ↑
    ↓
Glow intensity ↑

Beat detected
    ↓
Light pulse

Music becomes quiet
    ↓
Glow smoothly returns to idle state
```

Do NOT make the light flicker randomly.

The animation should feel intentional and smooth.

Use smoothing/attack/release behaviour so that:

```text
audio spike
     ↓
fast response

audio disappears
     ↓
slower fade
```

This should create a polished "breathing with the music" effect.

---

# 10. MUSIC SYNC MODES

Implement at least these modes:

### Off

Static ambient lighting.

### Pulse

Glow intensity reacts to audio amplitude.

### Beat

Detect rhythmic peaks and pulse the lighting.

### Spectrum

Different areas of the perimeter respond differently to frequency bands.

For example:

```text
Bass       → bottom
Mid        → left/right
Treble     → top
```

### Full Reactive

Combine:

- colour movement
    
- brightness
    
- glow radius
    
- pulse
    
- gradient movement
    

Use sensible smoothing so it remains visually pleasing.

---

# 11. ANIMATION MODES

Implement several animation modes.

At minimum:

### Static

No animation.

### Breathing

Slow continuous intensity movement.

### Flow

Colours slowly move around the display perimeter.

### Pulse

Light expands/contracts.

### Music Reactive

Audio controls the animation.

### Rainbow / Spectrum

Optional advanced mode.

All animation must support adjustable speed.

---

# 12. THICKNESS CONTROL

Create a thickness setting.

Example:

```text
Thickness

Thin ─────────●────── Thick
```

This controls how far inward/outward the glow extends.

The effect should support a very thin subtle rim as well as a large ambient wash.

---

# 13. GLOW CONTROL

Create a glow/intensity setting.

Example:

```text
Glow

Subtle ─────────●────── Strong
```

This should modify:

- opacity
    
- blur
    
- falloff
    
- overall brightness
    

without destroying the colour.

---

# 14. IDLE MODE

When no music is playing:

Do not simply disable the lighting.

Instead, provide an optional idle animation.

For example:

```text
music playing
    ↓
reactive mode

music stops
    ↓
smooth transition

idle mode
    ↓
subtle breathing/static glow
```

Allow the user to choose:

- keep glowing
    
- fade out
    
- switch to idle animation
    
- disable
    

---

# 15. SYSTEM TRAY APPLICATION

The application should primarily live in the Windows system tray.

On launch:

- do not necessarily open a large window
    
- start the background service
    
- show a tray icon
    

Tray menu:

```text
Lumn for Windows

● Active

Open Settings

Pause Lighting

Music Sync
    ✓ Enabled

Display
    Display 1

Animation
    Music Reactive

──────────────

Start with Windows
Settings
Quit
```

The application should continue running even after the settings window closes.

---

# 16. SETTINGS UI

Create a beautiful modern settings interface.

It should feel inspired by modern macOS utilities but remain native and appropriate for Windows.

Suggested sections:

### General

- Enable lighting
    
- Launch at startup
    
- Pause when fullscreen
    
- Pause when laptop battery is low
    

### Lighting

- Mode
    
- Primary colour
    
- Secondary colour
    
- Gradient
    
- Glow
    
- Thickness
    
- Animation speed
    

### Music

- Music sync
    
- Audio sensitivity
    
- Beat sensitivity
    
- Album-art colours
    
- Override album colours
    

### Display

- Selected display
    
- All displays
    
- Display preview
    

### Performance

- Quality
    
- FPS limit
    
- GPU acceleration
    
- Battery optimisation
    

### About

- Version
    
- Credits
    
- GitHub
    
- Check for updates
    

---

# 17. PERFORMANCE

This is extremely important.

The application is intended to run continuously.

Target:

- idle CPU: ideally <2%
    
- normal GPU usage: very low
    
- minimal RAM usage
    
- no unnecessary polling
    
- no memory leaks
    
- smooth 60 FPS animation
    
- optionally 30 FPS on battery
    
- adaptive rendering
    

Implement:

- frame-rate limiting
    
- dirty rendering where appropriate
    
- audio processing at an appropriate sample rate
    
- efficient colour calculations
    
- efficient blur
    
- GPU acceleration where beneficial
    

The application should not make the laptop noticeably hotter or drain the battery unnecessarily.

---

# 18. BATTERY OPTIMISATION

Detect whether the laptop is:

- plugged in
    
- running on battery
    

Allow separate settings.

Example:

```text
Plugged in:
60 FPS
Full glow
Music reactive

Battery:
30 FPS
Reduced glow
Simplified effects
```

Add:

```text
Automatically optimise for battery
```

---

# 19. FULLSCREEN DETECTION

Attempt to detect fullscreen applications.

Potential behaviour:

```text
Game launches
      ↓
Fullscreen detected
      ↓
Pause lighting
```

Allow the user to choose:

- Never pause
    
- Pause for fullscreen applications
    
- Pause only for games
    

Do not break the overlay or interfere with the fullscreen application.

---

# 20. AUDIO ARCHITECTURE

Investigate the appropriate Windows APIs for capturing system playback audio.

The application must:

- capture output/system audio
    
- never use microphone input
    
- never upload audio
    
- process audio locally
    
- gracefully handle devices changing
    
- handle no audio device
    
- handle audio device switching
    

Clearly document required Windows permissions.

---

# 21. NOW PLAYING

If feasible, implement a Windows now-playing integration.

Try to retrieve:

- song title
    
- artist
    
- album
    
- album artwork
    
- playback state
    

Use Windows media APIs where possible.

Display this information in the settings UI and/or a compact floating now-playing card.

Example:

```text
┌───────────────────────────────┐
│  [Album Art]                  │
│                               │
│  Song Title                   │
│  Artist Name                  │
│                               │
│  ─────────────●──────         │
│                               │
│  ◀       ❚❚       ▶          │
└───────────────────────────────┘
```

If Windows APIs don't expose something reliably, implement a graceful fallback.

---

# 22. USER EXPERIENCE

The application should feel:

- premium
    
- minimal
    
- fast
    
- polished
    
- modern
    
- unobtrusive
    
- responsive
    

Avoid:

- unnecessary menus
    
- huge configuration panels
    
- ugly default Windows controls
    
- excessive borders
    
- excessive text
    
- laggy animations
    

Use:

- subtle animations
    
- rounded controls
    
- good typography
    
- clear hierarchy
    
- smooth transitions
    
- intuitive sliders
    
- colour previews
    
- real-time visual feedback
    

---

# 23. PREVIEW MODE

The settings application should contain a live display preview.

Example:

```text
┌────────────────────────────────────┐
│                                    │
│             DISPLAY                │
│                                    │
│                                    │
└────────────────────────────────────┘

      Preview updates in real time
```

Changing:

- colour
    
- gradient
    
- thickness
    
- glow
    
- animation
    

should immediately affect the preview.

Ideally the preview should approximate the actual lighting effect.

---

# 24. CONFIGURATION STORAGE

Store settings locally.

Use an appropriate format such as:

```text
%APPDATA%/Lumn/
```

Possible structure:

```text
config.json
profiles/
logs/
cache/
```

Store:

- colours
    
- display configuration
    
- animation
    
- audio settings
    
- performance settings
    
- startup preference
    

Do not require an account.

Do not require cloud storage.

---

# 25. PROFILES

If practical, implement profiles.

Examples:

```text
Gaming
Spotify
Work
Chill
Minimal
```

Each profile can contain:

- colours
    
- animation
    
- glow
    
- thickness
    
- audio sensitivity
    
- display
    
- FPS
    

Allow quick switching.

---

# 26. SECURITY & PRIVACY

The application should be privacy-first.

Important rules:

- no microphone access
    
- no screen recording
    
- no uploading audio
    
- no unnecessary telemetry
    
- no unnecessary network requests
    
- local colour extraction
    
- local audio analysis
    

Clearly document what permissions the application uses.

---

# 27. PROJECT STRUCTURE

Create a clean professional project structure.

For example:

```text
LumnWindows/
│
├── src/
│   ├── App/
│   ├── UI/
│   ├── Rendering/
│   ├── Audio/
│   ├── Media/
│   ├── Lighting/
│   ├── Displays/
│   ├── Settings/
│   ├── SystemTray/
│   ├── Performance/
│   └── Utilities/
│
├── tests/
│
├── assets/
│
├── docs/
│
├── scripts/
│
├── README.md
├── ARCHITECTURE.md
└── LICENSE
```

Adapt this structure to whichever technology stack you choose.

Keep responsibilities separated.

---

# 28. DEVELOPMENT PROCESS

Do not attempt to build everything in one giant implementation.

Work in phases.

## Phase 1 — Research

Inspect the reference website and document:

- features
    
- UI
    
- expected behaviour
    
- technical challenges
    

Create:

```text
docs/REFERENCE_ANALYSIS.md
```

## Phase 2 — Architecture

Choose the Windows technology stack.

Create:

```text
docs/ARCHITECTURE.md
```

Explain:

- UI framework
    
- renderer
    
- audio system
    
- media integration
    
- configuration
    
- system tray
    
- overlay architecture
    

## Phase 3 — Minimal Prototype

Build:

- transparent overlay
    
- display detection
    
- static coloured border
    
- system tray
    
- basic settings window
    

Get this working first.

## Phase 4 — Rendering

Implement:

- gradients
    
- glow
    
- thickness
    
- animation
    
- smooth transitions
    

## Phase 5 — Audio

Implement:

- system audio capture
    
- RMS analysis
    
- frequency analysis
    
- beat detection
    
- music-reactive lighting
    

## Phase 6 — Media

Implement:

- now-playing detection
    
- album artwork
    
- colour extraction
    

## Phase 7 — Polish

Implement:

- refined settings UI
    
- animations
    
- profiles
    
- battery optimisation
    
- fullscreen detection
    
- error handling
    

## Phase 8 — Testing

Test:

- single monitor
    
- multiple monitors
    
- different resolutions
    
- high DPI
    
- fullscreen games/apps
    
- Spotify
    
- browser media
    
- system audio
    
- no audio
    
- headphones
    
- Bluetooth audio
    
- laptop battery
    
- sleep/wake
    
- monitor disconnect/reconnect
    

---

# 29. TESTING REQUIREMENTS

Create automated tests wherever practical.

Also create a manual testing checklist.

Test for:

### Rendering

- correct monitor bounds
    
- correct DPI scaling
    
- correct glow positioning
    
- no screen obstruction
    
- smooth animation
    

### Audio

- system audio captured
    
- microphone never used
    
- device changes handled
    
- no audio handled
    
- beat detection works
    

### Performance

Measure:

- CPU
    
- GPU
    
- RAM
    
- FPS
    

Test both:

```text
Idle
```

and:

```text
Music Reactive
```

---

# 30. ERROR HANDLING

The application must never simply crash because:

- audio capture fails
    
- a monitor disconnects
    
- album artwork isn't available
    
- media metadata isn't available
    
- permissions are denied
    
- Windows changes audio devices
    
- a fullscreen application launches
    
- display scaling changes
    

Show useful error messages and recover automatically where possible.

---

# 31. INSTALLER

Eventually produce a proper Windows installer.

The user should be able to install the app normally.

The installer should:

- install the application
    
- create shortcuts where appropriate
    
- optionally enable startup
    
- uninstall cleanly
    
- preserve settings unless the user chooses to remove them
    

Produce a distributable:

```text
.exe
```

or appropriate Windows installer package.

---

# 32. IMPORTANT: DO NOT FAKE FEATURES

Do not create fake buttons that don't work.

If the UI says:

```text
Music Sync
```

then music sync must actually work.

If the UI says:

```text
Album Colours
```

then it should actually attempt to obtain album artwork and extract colours.

If something cannot realistically be implemented on Windows, document the limitation rather than pretending it works.

---

# 33. IMPORTANT: WINDOWS ADAPTATION

The original application is built for Mac.

Do NOT blindly recreate Mac-specific functionality.

For example, the original describes:

- macOS menu bar
    
- Mac display behaviour
    
- Mac system audio permission
    
- Apple Silicon
    
- macOS lock-screen behaviour
    

For Windows, find the closest technically appropriate equivalents.

Where there is no direct equivalent, design a Windows-native alternative.

The objective is:

> "What would Lumn look and feel like if its developers had originally built it specifically for Windows?"

rather than:

> "How can we hack the Mac application onto Windows?"

---

# 34. VISUAL QUALITY BAR

The final product should look like something that could realistically be released on a modern software marketplace.

Do not settle for:

- default WPF controls
    
- basic HTML-looking forms
    
- placeholder graphics
    
- ugly sliders
    
- basic rectangles
    
- generic system dialogs
    

Spend time on:

- spacing
    
- typography
    
- animation
    
- shadows
    
- blur
    
- colour transitions
    
- micro-interactions
    
- loading states
    
- hover states
    
- disabled states
    
- error states
    

---

# 35. DOCUMENTATION

Create:

```text
README.md
ARCHITECTURE.md
docs/REFERENCE_ANALYSIS.md
docs/BUILD.md
docs/TESTING.md
docs/PRIVACY.md
```

README should explain:

- what the app does
    
- supported Windows versions
    
- installation
    
- development setup
    
- building
    
- troubleshooting
    

BUILD should explain exactly how to produce the Windows executable.

---

# 36. GIT

Initialize a Git repository.

Create sensible commits as you work.

Example:

```text
Initial project architecture
Implement display detection
Implement transparent lighting overlay
Implement lighting renderer
Implement animation engine
Implement system audio capture
Implement music reactive lighting
Implement album art extraction
Implement system tray
Implement settings UI
Implement profiles
Implement performance optimisation
Implement installer
```

Do not commit:

- secrets
    
- API keys
    
- personal files
    
- build output
    
- credentials
    

Create a proper `.gitignore`.

---

# 37. FINAL DELIVERABLE

At the end, I want:

1. A working Windows desktop application.
    
2. A polished settings interface.
    
3. A transparent ambient lighting overlay.
    
4. Manual colours.
    
5. Gradients.
    
6. Glow control.
    
7. Thickness control.
    
8. Animation modes.
    
9. Music-reactive lighting.
    
10. System-audio capture.
    
11. Album-art colour extraction where supported.
    
12. Multi-monitor support.
    
13. System-tray operation.
    
14. Startup option.
    
15. Battery optimisation.
    
16. Fullscreen detection where practical.
    
17. Local configuration.
    
18. No account requirement.
    
19. Privacy-first architecture.
    
20. Windows installer.
    
21. Complete documentation.
    
22. Tests.
    
23. Clean project structure.
    

---

# 38. HOW YOU SHOULD WORK

You have permission to inspect the existing repository and create/modify files as necessary.

Before making major architectural decisions:

1. Inspect the environment.
    
2. Inspect available SDKs/runtimes.
    
3. Determine the operating system.
    
4. Determine available graphics capabilities.
    
5. Determine available audio APIs.
    
6. Determine the best technology stack.
    

Then proceed autonomously.

Do not repeatedly ask me for permission to implement obvious parts.

If a technical decision is ambiguous, choose the most robust practical solution and document the reasoning.

Prioritize a **working application over unnecessary complexity**.

Build incrementally and test after each major subsystem.

If a feature is difficult to implement exactly, implement the closest reliable Windows-native equivalent.

---

# 39. FIRST ACTION

Do NOT immediately start writing the application.

First:

### Step 1

Inspect the repository/environment.

### Step 2

Analyse the Lumn website:

[https://www.trylumn.xyz/](https://www.trylumn.xyz/)

### Step 3

Create:

```text
docs/REFERENCE_ANALYSIS.md
```

### Step 4

Create:

```text
docs/ARCHITECTURE.md
```

### Step 5

Choose the technology stack.

### Step 6

Explain the architecture briefly in the terminal.

### Step 7

Begin implementing Phase 1.

Continue through the phases without waiting for me unless you encounter a genuinely blocking decision.

The final standard should be:

> **A polished Windows-native recreation of the Lumn concept that feels like a real commercial application, not a coding demo.**