using System;
using System.Collections.Generic;
using Windows.Devices.Lights.Effects;

namespace Synaesthesia
{
    internal abstract class CustomLightingEffect : LightingEffect
    {
        private LampArrayCustomEffect m_effect;

        // This value represents 30 FPS refresh rate for Custom effects
        private const int m_callbackIntervalMs = 33;

        protected struct LampFadeout
        {
            public Windows.UI.Color Color;
            public int FramesLeft;
        }

        protected Dictionary<int, LampFadeout> m_lampFadeouts = new();
        protected int m_fadeoutFrameCount = 10;

        protected Windows.UI.Color[] m_lampColors;

        public CustomLightingEffect(MainWindow mainWindow, ILampDevice lampArray) : base(mainWindow, lampArray)
        {
            m_lampColors = new Windows.UI.Color[lampArray.LampCount];
        }

        public override ILampArrayEffect GetEffect()
        {
            if (m_effect == null)
            {
                m_effect = new LampArrayCustomEffect(HardwareLampArray, m_lampIndices);
                m_effect.UpdateRequested += CustomEffectUpdateRequested;
                m_effect.UpdateInterval = TimeSpan.FromMilliseconds(m_callbackIntervalMs);
            }

            return m_effect;
        }

        private void CustomEffectUpdateRequested(LampArrayCustomEffect sender, LampArrayUpdateRequestedEventArgs args)
        {
            if (sender == m_effect)
            {
                args.SetColorsForIndices(RenderFrame(), m_lampIndices);
            }
        }

        public override Windows.UI.Color[] RenderFrame()
        {
            DoCustomEffectUpdate();
            return m_lampColors;
        }

        protected abstract void DoCustomEffectUpdate();
    }
}
