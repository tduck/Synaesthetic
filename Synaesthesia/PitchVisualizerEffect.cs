using Microsoft.UI;
using System;
using System.Collections.Generic;
using System.Linq;
using Windows.System;

namespace Synaesthesia
{
    internal class PitchVisualizerEffect : CustomLightingEffect
    {
        private float m_pitchConfidenceThreshold = 0.7f;

        private enum Pitch : int
        {
            C = 0,
            CSharp = 1,
            D = 2,
            DSharp = 3,
            E = 4,
            F = 5,
            FSharp = 6,
            G = 7,
            GSharp = 8,
            A = 9,
            ASharp = 10,
            B = 11
        };

        private struct PitchVisualInfo
        {
            // public Color color;
            public readonly Windows.UI.Color Color;
            public readonly List<VirtualKey> Keys;

            public PitchVisualInfo(Windows.UI.Color colorIn, List<VirtualKey> vks)
            {
                Color = colorIn;
                Keys = vks;
            }
        };

        /* Assume en-US QWERTY for this effect */
        private static readonly List<PitchVisualInfo> s_pitchInfos =
        [
            new PitchVisualInfo(ColorHelper.FromArgb(0xFF, 255, 0, 128),     // rose
            [
                VirtualKey.Escape,
                VirtualKey.Tab,
                VirtualKey.Shift,
                VirtualKey.LeftShift,
                VirtualKey.RightShift,
                VirtualKey.Control,
                VirtualKey.LeftControl,
                VirtualKey.RightControl,
                VirtualKey.CapitalLock,
                VirtualKey.Enter,
                VirtualKey.Back,
                VirtualKey.F11,
                VirtualKey.F12,
                (VirtualKey) 0xC0, /* ~ key */
                (VirtualKey) 0xDC, /* \ key */
            ]), /* C */ 
            new PitchVisualInfo(Colors.Magenta,
            [
                VirtualKey.A,
                VirtualKey.Q,
                VirtualKey.Number1,
            ]), /* C# */
            new PitchVisualInfo(Colors.Lime,
            [
                VirtualKey.F1,
                VirtualKey.Number2,
                VirtualKey.S,
                VirtualKey.X,
                VirtualKey.Z,
                VirtualKey.W,
                VirtualKey.LeftWindows
            ]), /* D */ 
            new PitchVisualInfo(Colors.White,
            [
                VirtualKey.F2,
                VirtualKey.Number3,
                VirtualKey.D,
                VirtualKey.E
            ]), /* D# */
            new PitchVisualInfo(Colors.Yellow,
            [
                VirtualKey.F,
                VirtualKey.V,
                VirtualKey.C,
                VirtualKey.R,
                VirtualKey.Number4,
                VirtualKey.F3
            ]), /* E */
            new PitchVisualInfo(Colors.Orange,
            [
                VirtualKey.G,
                VirtualKey.B,
                VirtualKey.T,
                VirtualKey.Number5,
                VirtualKey.F4,
                VirtualKey.Space
            ]), /* F */
            new PitchVisualInfo(ColorHelper.FromArgb(0xFF, 0, 255, 128),     // spring green
            [
                VirtualKey.F5,
                VirtualKey.Number6,
                VirtualKey.Number7,
                VirtualKey.Y,
                VirtualKey.H
            ]), /* F# */
            new PitchVisualInfo(Colors.Cyan,
            [
                VirtualKey.F6,
                VirtualKey.Number8,
                VirtualKey.U,
                VirtualKey.J,
                VirtualKey.N,
                VirtualKey.M
            ]), /* G */
            new PitchVisualInfo(ColorHelper.FromArgb(0xFF, 0, 128, 255),     // azure
            [
                VirtualKey.F7,
                VirtualKey.Number9,
                VirtualKey.I,
                VirtualKey.K
            ]), /* G# */
            new PitchVisualInfo(Colors.Red,
            [
                VirtualKey.F8,
                VirtualKey.Number0,
                VirtualKey.O,
                VirtualKey.L,
                (VirtualKey) 0xBC, /* , key */
                (VirtualKey) 0xBE, /* . key */
            ]), /* A */
            new PitchVisualInfo(Colors.Blue,
            [
                VirtualKey.F9,
                VirtualKey.P,
                (VirtualKey) 0xBD, /* - key */
                (VirtualKey) 0xBA, /* ; key */
            ]), /* A# */
            new PitchVisualInfo(ColorHelper.FromArgb(0xFF, 160, 0, 255),     // purple
            [
                VirtualKey.F10,
                (VirtualKey) 0xBB, /* = key */
                (VirtualKey) 0xDB, /* [ key */
                (VirtualKey) 0xDD, /* ] key */
                (VirtualKey) 0xDE, /* ' key */               
                (VirtualKey) 0xBF /* / key */
            ]) /* B */
        ];

        // The color this effect gives a pitch class (C = 0), so other effects can match it
        internal static Windows.UI.Color ColorFor(int pitchClass) => s_pitchInfos[pitchClass].Color;

        private Dictionary<Pitch, List<int>> m_pitchMap = [];
        private const float RowPenalty = 0.1f;   // how much a different row counts against a key, relative to distance across

        public PitchVisualizerEffect(MainWindow mainWindow, ILampDevice lampArray) : base(mainWindow, lampArray)
        {
            if (m_lampArray.SupportsVirtualKeys)
            {
                for (int i = 0; i < s_pitchInfos.Count; i++)
                {
                    var pitch = (Pitch)i;
                    var pitchInfo = s_pitchInfos[i];

                    List<int> indices = [];
                    foreach (var vk in pitchInfo.Keys)
                    {
                        indices.AddRange(m_lampArray.GetIndicesForKey(vk));
                    }

                    if (indices.Count > 0)
                    {
                        m_pitchMap[pitch] = indices;
                    }
                }

                AddUnmappedLamps();
            }
        }

        // Keys outside the note lists (Alt, the Menu key, the navigation block) and lamps that
        // aren't keys at all (edge lighting) join the note of the nearest mapped key column:
        // the closest mapped lamp across the keyboard, with a small penalty for being in another
        // row. Alt then follows the keys above it, and the whole keyboard lights.
        private void AddUnmappedLamps()
        {
            var noteOf = new Dictionary<int, Pitch>();
            foreach (var (pitch, indices) in m_pitchMap)
            {
                foreach (var index in indices)
                {
                    noteOf[index] = pitch;
                }
            }

            if (noteOf.Count == 0)
            {
                return;
            }

            var mapped = noteOf.Keys.Select(i => (Index: i, Position: m_lampArray.GetLampInfo(i).Position)).ToArray();
            for (int i = 0; i < m_lampArray.LampCount; i++)
            {
                if (noteOf.ContainsKey(i))
                {
                    continue;
                }

                var position = m_lampArray.GetLampInfo(i).Position;
                var nearest = mapped.MinBy(m => Math.Abs(m.Position.X - position.X) + RowPenalty * Math.Abs(m.Position.Y - position.Y));
                m_pitchMap[noteOf[nearest.Index]].Add(i);
            }
        }

        protected override void DoCustomEffectUpdate()
        {
            var analyzer = AudioAnalyzer.Shared;
            if (!analyzer.IsCapturing)
            {
                // Nothing to analyze (no output device, or capture failed)
                Array.Fill(m_lampColors, MainWindow.NoAudioColor);
                return;
            }

            if (m_pitchMap.Count == 0)
            {
                // TODO: Support for non-vk devices
                return;
            }

            // Light the keys of every pitch class that is strong right now. Pitches are scaled
            // so the strongest is 1, and are all 0 when the audio is near silent.
            var pitches = analyzer.Latest.Pitches;
            for (var i = 0; i < pitches.Length; i++)
            {
                if (pitches[i] > m_pitchConfidenceThreshold && m_pitchMap.TryGetValue((Pitch)i, out var pitchMapKeys))
                {
                    var color = s_pitchInfos[i].Color;
                    foreach (var key in pitchMapKeys)
                    {
                        m_lampFadeouts[key] = new LampFadeout { Color = color, FramesLeft = m_fadeoutFrameCount };
                    }
                }
            }

            for (int i = 0; i < m_lampArray.LampCount; i++)
            {
                if (!m_lampFadeouts.TryGetValue(i, out var fadeout))
                {
                    m_lampColors[i] = Colors.Black;
                    continue;
                }

                fadeout.FramesLeft--;
                if (fadeout.FramesLeft == 0)
                {
                    m_lampColors[i] = Colors.Black;
                    m_lampFadeouts.Remove(i);
                }
                else
                {
                    float scale = (float)fadeout.FramesLeft / m_fadeoutFrameCount;
                    byte r = (byte)(fadeout.Color.R * scale);
                    byte g = (byte)(fadeout.Color.G * scale);
                    byte b = (byte)(fadeout.Color.B * scale);

                    m_lampColors[i] = ColorHelper.FromArgb(0xFF, r, g, b);
                    m_lampFadeouts[i] = fadeout;
                }
            }
        }
    }
}
