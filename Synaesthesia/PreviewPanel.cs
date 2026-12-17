using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using System;
using System.IO;

namespace Synaesthesia
{
    // Draws the captured keyboard and runs the selected effect on it
    public sealed class PreviewPanel : UserControl
    {
        private const double PixelsPerMeter = 3000;      // pixels per meter, before the Viewbox resizes it
        private const double LampSize = 42;

        private MainWindow m_mainWindow;
        private DispatcherQueueTimer m_timer;
        private SolidColorBrush[] m_brushes;
        private VirtualLampDevice m_device;
        private LightingEffect m_effect;
        private string m_mode;

        public void Start(MainWindow mainWindow)
        {
            m_mainWindow = mainWindow;
            m_timer = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();

            try
            {
                m_device = VirtualLampDevice.Load(System.IO.Path.Combine(AppContext.BaseDirectory, "LampArrayData", "ctrl-keyboard.json"));
            }
            catch (Exception e)
            {
                Content = new TextBlock { Text = $"Couldn't load the lamp data: {e.Message}", TextWrapping = TextWrapping.Wrap };
                return;
            }

            var canvas = new Canvas
            {
                Width = m_device.BoundingBox.X * PixelsPerMeter + LampSize,
                Height = m_device.BoundingBox.Y * PixelsPerMeter + LampSize
            };

            m_brushes = new SolidColorBrush[m_device.LampCount];
            for (int i = 0; i < m_device.LampCount; i++)
            {
                var position = m_device.GetLampInfo(i).Position;
                m_brushes[i] = new SolidColorBrush(Colors.Black);
                var lamp = new Rectangle
                {
                    Width = LampSize,
                    Height = LampSize,
                    RadiusX = 6,
                    RadiusY = 6,
                    Fill = m_brushes[i],
                    Stroke = new SolidColorBrush(Colors.DimGray),
                    StrokeThickness = 1
                };
                Canvas.SetLeft(lamp, position.X * PixelsPerMeter);
                Canvas.SetTop(lamp, position.Y * PixelsPerMeter);
                canvas.Children.Add(lamp);
            }

            Content = new Grid
            {
                Background = new SolidColorBrush(Colors.Black),
                Padding = new Thickness(10),
                Children = { new Viewbox { Child = canvas } }
            };
            m_timer.Interval = TimeSpan.FromMilliseconds(33);
            m_timer.Tick += (_, _) => RenderFrame();
            m_timer.Start();
        }

        private void RenderFrame()
        {
            if (m_mode != m_mainWindow.SelectedMode)
            {
                m_mode = m_mainWindow.SelectedMode;
                m_effect = m_mainWindow.CreateEffect(m_device);
            }

            if (m_effect == null)
            {
                return;
            }

            var colors = m_effect.RenderFrame();
            for (int i = 0; i < m_brushes.Length; i++)
            {
                // Show alpha as brightness against black
                var color = colors[i];
                m_brushes[i].Color = ColorHelper.FromArgb(0xFF,
                    (byte)(color.R * color.A / 255), (byte)(color.G * color.A / 255), (byte)(color.B * color.A / 255));
            }
        }
    }
}
