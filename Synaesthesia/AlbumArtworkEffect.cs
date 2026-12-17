using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media.Imaging;
using SpotifyAPI.Web;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading.Tasks;
using Windows.Devices.Lights;
using Windows.Devices.Lights.Effects;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Synaesthesia
{
    internal class AlbumArtworkEffect : LightingEffect
    {
        private LampArrayBitmapEffect m_effect;
        private readonly Windows.UI.Color[] m_previewColors;
        private SoftwareBitmap m_sampledBitmap;
        private byte[] m_pixels;

        // The artwork from Windows' media session (see SystemMediaSession), or null if there is none
        private SoftwareBitmap CurrentArtwork => m_mainWindow.MediaSession.Artwork;

        public AlbumArtworkEffect(MainWindow mainWindow, ILampDevice lampArray) : base(mainWindow, lampArray)
        {
            m_previewColors = new Windows.UI.Color[lampArray.LampCount];
        }

        public override ILampArrayEffect GetEffect()
        {
            if (m_effect == null)
            {
                m_effect = new LampArrayBitmapEffect(HardwareLampArray, m_lampIndices);
                m_effect.BitmapRequested += BitmapEffectUpdateRequested;
                m_effect.UpdateInterval = TimeSpan.FromMilliseconds(500);
            }

            return m_effect;
        }

        // Approximates LampArrayBitmapEffect by sampling the artwork under each lamp
        public override Windows.UI.Color[] RenderFrame()
        {
            var artwork = CurrentArtwork;
            if (artwork == null)
            {
                return m_previewColors;
            }

            if (m_sampledBitmap != artwork)
            {
                m_sampledBitmap = artwork;
                using var bgra = SoftwareBitmap.Convert(m_sampledBitmap, BitmapPixelFormat.Bgra8);
                m_pixels = new byte[4 * bgra.PixelWidth * bgra.PixelHeight];
                bgra.CopyToBuffer(m_pixels.AsBuffer());
            }

            int width = m_sampledBitmap.PixelWidth;
            int height = m_sampledBitmap.PixelHeight;
            var box = m_lampArray.BoundingBox;
            for (int i = 0; i < m_previewColors.Length; i++)
            {
                var position = m_lampArray.GetLampInfo(i).Position;
                int x = Math.Clamp((int)(position.X / box.X * width), 0, width - 1);
                int y = Math.Clamp((int)(position.Y / box.Y * height), 0, height - 1);
                int offset = 4 * (y * width + x);
                m_previewColors[i] = Windows.UI.Color.FromArgb(0xFF, m_pixels[offset + 2], m_pixels[offset + 1], m_pixels[offset]);
            }

            return m_previewColors;
        }

        private void BitmapEffectUpdateRequested(LampArrayBitmapEffect sender, LampArrayBitmapRequestedEventArgs args)
        {
            var artwork = CurrentArtwork;
            if (artwork != null)
            {
                args.UpdateBitmap(artwork);
            }
        }
    }
}
