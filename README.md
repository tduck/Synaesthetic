# Synaesthesia

An RGB music visualizer for Windows that lights up your keyboard and other RGB devices in time with whatever you're listening to. It works with any app that plays media on your PC, including music and video players and web browsers, with no account or sign-in needed.

## How it works

- **Lighting** goes to any device Windows supports for Dynamic Lighting, through `Windows.Devices.Lights.LampArray`.
- **Audio-reactive effects** analyze what your PC is playing, so they follow any app's sound: the pitch, volume, stereo volume and EQ visualizers.
- **Now Playing** (track details, album artwork, play/pause, next, previous, seeking) comes from Windows' media controls, the same ones the volume flyout uses. The Album Artwork effect lights your devices with the current cover art.
- **The volume slider** sets the playing app's level in the Windows volume mixer.
- **A preview** shows the selected effect on any connected device, or on a sample keyboard layout when none is selected.
