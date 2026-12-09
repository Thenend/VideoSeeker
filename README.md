# VideoSeeker

**English** · [Español](README.es.md)

A lightweight video player for Windows, built for reviewing recordings, gameplay, animation or any video you want to examine closely, frame by frame. It starts fast, plays the usual formats without installing codecs, and gives you quick ways to move around a video: instant frame stepping in both directions, a zoomable timeline, region bookmarks and side-by-side comparison of two videos.

<a href="https://apps.microsoft.com/detail/9N1XLG37QHWQ?mode=direct"><img src="https://get.microsoft.com/images/en-us%20dark.svg" alt="Get it from Microsoft" width="200"></a>

Free and open source (GPL v3). No ads, no accounts, no data collection.

## Features

**Playback**
- Plays MKV, MP4, AVI, MOV, WebM and other common files with H.264, HEVC, AV1 or VP9 video and AAC, AC3, DTS and similar audio, with nothing else to install. Several audio and subtitle tracks, with a preferred language for each.
- Speed from −20× to 20× (negative plays in reverse), changed from the speed button, with the mouse wheel over the video or with J / K / L.
- Separate loops for the whole video and for the zoomed range.
- Fullscreen with no interface: the controls float in when you move the mouse to the bottom, or stay pinned with Tab.
- Back and forward through the videos you have opened, like browser tabs, with the arrows next to *Open video*, the mouse side buttons or the browser keys. Each video reopens where you left it.

**Folder browser**
- Ctrl + E opens a strip across the top of the window with the subfolders and videos of the current video's folder, newest first (or by name or size). Click one to play it; scroll with the wheel or by dragging with the middle button; Ctrl + Page Up / Page Down go to the previous / next video in the folder, even with the strip closed.
- Thumbnails that show something useful, not the first frame: VideoSeeker looks at a few frames across each video and skips black, white or flat ones. They are made in the background at the lowest priority, so playback is not affected, and kept for next time.
- Each card shows the duration, how far you watched and how many bookmarks it has; the open video is framed. Drag a card onto the window to compare, or right-click it to compare, copy the file or show it in Explorer.
- Move the mouse across a thumbnail to skim through the video: ten frames from start to end, each with its time, made the first time and kept for next time.
- Pick a video's thumbnail yourself: right-click the image and choose *Use this frame as the video's thumbnail*. It stays even if you rename or move the file.
- Search box to filter the folder by name, and a drop-down with your drives and recent folders (remove one with its ×).

**Frame-accurate inspection**
- Up / Down (or `,` / `.`) step one frame instantly, forwards and backwards: nearby frames are kept in a cache on the graphics card, so going back never waits for the decoder.
- Drag over the image to scrub frame by frame. Dragging the seek bar always shows the exact frame, even on heavy 4K files.
- Exact frame number and time, as `01:23.456` or as a `hh:mm:ss:ff` timecode.
- Hover over either bar to see a thumbnail of the frame at that point without going there.
- Ctrl + mouse wheel over the image (or the wheel while holding the middle button) zooms into it around the cursor, up to single pixels; Ctrl + drag or middle-drag pans. The view stays put while you play, pause and step, a minimap shows where you are, and Ctrl + 0 shows the whole image again.

**Zoom bar**
- Right-drag on the seek bar (or press Z, or Ctrl + mouse wheel) to open a second bar with just that range, with a tick for every frame.
- Set the range to the exact frame with I / O, measure it in seconds and frames, and loop it smoothly straight from the cache (Shift + R).
- Optionally, fill the zoom bar with a strip of thumbnails of the frames in the range.

**Bookmarks**
- Every bookmark is a named region (from a single frame upwards). Press B to create one from the zoomed range or the current frame, then drag its ends on either bar to adjust it.
- Give each one a label (with its own name and color) or just a color, so they are easy to tell apart. Filter and search by label in the bookmarks panel.
- Bookmarks panel (Ctrl + B) with thumbnails and a search box, for this video or for every video; keys 1–9 and 0 jump to the first ten, `[` and `]` to the previous and next.
- Collections: separate sets of bookmarks (for example *Work* and *Personal*), switched from the panel.
- Share them: export a video's bookmarks next to the video, or a whole collection, and drag the file onto another VideoSeeker to merge it.
- App-wide undo and redo (Ctrl + Z / Ctrl + Y), even for changes made to other videos.

**Compare two videos**
- Drag a second video onto an edge of the window (or press Ctrl + Shift + O) to open it alongside the first. You can also compare with another part of the same video or with a bookmark.
- Each video has its own timeline and controls right under it, so it is always clear which bar moves which video.
- Sync them (Ctrl + L) and they move together frame by frame, including while playing, even with different frame rates. Hold Alt to move just one of them.
- Wipe view (W): both videos in the same place with a line you drag to see more of one or the other.
- Export a clip of both videos, side by side, in a single MP4.

**Export clips**
- Ctrl + M exports the zoomed range or a bookmark as a clip, in the background: exact original (same codec, cut at the exact frame), direct copy without re-encoding (instant, starts at a keyframe) or light MP4 for sharing.
- *At another speed…*: slow motion or fast motion, with a small looping preview, with or without sound (the sound keeps its pitch). Only real frames, nothing invented.

**And also**
- Interface in English, Spanish, French, German, Italian and Brazilian Portuguese. It follows the Windows language by default; change it in Settings → General → Language.
- Settings window (Ctrl + ,) with jump lengths, wheel behaviour, time format, bookmark colors, preferred languages, frame cache size, hardware decoding, clip size and data folder. Every change applies at once.
- Can be set as the default video player from Settings, with no administrator rights.

## Download

- **Microsoft Store** (recommended): [VideoSeeker in the Microsoft Store](https://apps.microsoft.com/detail/9N1XLG37QHWQ). Installs and updates by itself. Installed from the Store, VideoSeeker asks once, on the fifth day you open a video with it, whether you'd like to rate it, using the Store's own dialog.
- **Portable zip**: from the [releases page](https://github.com/Thenend/VideoSeeker/releases/latest). Unzip it and run `VideoSeeker.exe`: no installation and no administrator rights. If Windows warns you when opening it ("Windows protected your PC"), click "More info" → "Run anyway". The zip can be older than the Store version.

Requirements: Windows 10 or 11, 64-bit, and a graphics card with DirectX 11 (any recent Intel, AMD or NVIDIA).

## Keyboard and mouse

| Action | Keys / mouse |
| --- | --- |
| Play / pause | Space, K, click on the video |
| Next / previous frame | ↑ / ↓, `.` / `,`, or drag right / left over the image |
| Jump 5 s (Shift: 1 s, Alt: 30 s) | ← / →, mouse wheel over the seek bar |
| Reverse / faster / pause | J / L / K (hold K and press J or L for single frames) |
| Speed | Wheel over the video or the speed button; middle click resets to 1× |
| Start / last frame | Home / End |
| Fullscreen | F, Enter, double-click on the video (Esc to leave; Tab pins the controls) |
| Mute · audio track · subtitles | M · A · S |
| Open a video | Ctrl + O, or drag it onto the window |
| Back / forward through opened videos | Mouse side buttons, or the arrows next to *Open video* |
| Folder browser · previous / next video in the folder | Ctrl + E · Ctrl + Page Up / Page Down |
| In the folder browser: parent folder · refresh · search | Backspace or Alt + ↑ · F5 · Ctrl + F |
| Zoom into a range | Right-drag on a bar, Z (±5 s), Ctrl + wheel on a bar |
| Zoom into the image · pan · whole image · actual size | Ctrl + wheel over the image, wheel with the middle button held (or Ctrl + + / −) · Ctrl + drag or middle-drag · Ctrl + 0 · Ctrl + 1 |
| Range start / end at the current frame | I / O (Shift + I / O go there; Alt + X clears) |
| Loop the video · loop the range | R · Shift + R |
| New bookmark | B |
| Rename · delete · undo · redo | F2 · Delete · Ctrl + Z · Ctrl + Y |
| Go to bookmark | 1–9, 0 · `[` / `]` (or Page Up / Page Down) |
| Bookmarks panel · search | Ctrl + B · Ctrl + F |
| Hide bookmark marks | Ctrl + Shift + B |
| Label on the selected bookmark | Alt + 1–9 |
| Export clip · clip of both videos | Ctrl + M · Ctrl + Shift + M |
| Compare with another video · sync · wipe | Ctrl + Shift + O · Ctrl + L · W |
| Settings | Ctrl + , |

## Your data

Settings, bookmarks and the position of each video are saved as JSON files only on your PC: in a `data` folder next to the program in the portable version, or in the app's own folder when installed from the Store. Settings → General shows where it is and lets you move it. VideoSeeker does not connect to the internet on its own; see the [privacy policy](https://thenend.github.io/VideoSeeker/privacidad/).

## Build from source

Requirements: Windows 10/11 x64 and the .NET 10 SDK. Visual Studio is not needed.

```powershell
pwsh scripts/fetch-deps.ps1                                  # downloads libmpv and FFmpeg into deps/
dotnet publish src/VideoSeeker.App -c Release -o out/app     # builds with ReadyToRun
out/app/VideoSeeker.exe "path\to\video.mkv"
```

Packaging:

```powershell
pwsh scripts/make-portable.ps1     # out/dist/VideoSeeker-<date>-<commit>-win-x64.zip (self-contained)
pwsh scripts/make-msix.ps1         # out/msix/VideoSeeker-<version>-x64.msix (the Store signs it)
```

Self-tests: `pwsh scripts/selftest.ps1` builds into `out\selftest` and runs the app's built-in tests with their own test data (`-Full` runs all of them). They open a window on the desktop while they run.

Code layout:

| Folder | What it holds |
| --- | --- |
| `src/VideoSeeker.App` | The WPF app: window, bars, bookmarks, settings, clip export, translations (`Localization/`) |
| `src/VideoSeeker.Playback` | Playback through libmpv |
| `src/VideoSeeker.Inspect` | The inspection engine: FFmpeg decoding into a Direct3D 11 frame cache, frame index, thumbnails |
| `scripts/` | Dependencies, packaging, self-tests |
| `docs/` | Support and privacy pages, icon, and the development notes |

The development notes (`docs/STATUS.md`, `docs/PLAN.md`) and the code comments are in Spanish.

## Contributing

Bug reports, ideas and pull requests are welcome. See [CONTRIBUTING.md](CONTRIBUTING.md), which also includes a small request if you fork the project.

## Support

VideoSeeker is free. If you find it useful, you can support it with the **Support** button at the bottom of Settings, or the **Sponsor** button on this page. Both lead to the [support page](https://thenend.github.io/VideoSeeker/apoyar/).

## License

VideoSeeker is free software: you can use, copy, modify and redistribute it under the terms of the [GNU GPL v3](LICENSE) or later. It uses [mpv](https://mpv.io) and [FFmpeg](https://ffmpeg.org), which are also GPL; third-party components are listed in [scripts/portable/LICENSES.txt](scripts/portable/LICENSES.txt).
