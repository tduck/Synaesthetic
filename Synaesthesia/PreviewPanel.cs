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
    // Draws a device's lamps and runs the selected effect on them: the device picked in the
    // device list, or the captured CTRL keyboard layout when none is picked.
    public sealed class PreviewPanel : UserControl
    {
        private const double PixelsPerMeter = 3000;      // pixels per meter, before the Viewbox resizes it
        private const double LampSize = 42;

        private MainWindow m_mainWindow;
        private DispatcherQueueTimer m_timer;
        private SolidColorBrush[] m_brushes;
        private ILampDevice m_device;
        private LightingEffect m_effect;
        private string m_mode;
        private bool m_stopped;

        private VirtualLampDevice m_fallbackDevice;
        private string m_fallbackError;

        public void Start(MainWindow mainWindow)
        {
            m_mainWindow = mainWindow;

            try
            {
                m_fallbackDevice = VirtualLampDevice.Load(System.IO.Path.Combine(AppContext.BaseDirectory, "LampArrayData", "ctrl-keyboard.json"));
            }
            catch (Exception e)
            {
                m_fallbackError = $"Couldn't load the lamp data: {e.Message}";
            }

            ShowDevice(null, null);

            m_timer = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
            m_timer.Interval = TimeSpan.FromMilliseconds(33);
            m_timer.Tick += (_, _) => RenderFrame();
            m_timer.Start();

            // The window's XAML is torn down after it closes; stop drawing into it first.
            mainWindow.Closed += (_, _) => Stop();
        }

        public void Stop()
        {
            m_stopped = true;
            m_timer?.Stop();
            m_effect = null;
        }

        // Shows device, or the CTRL keyboard layout if device is null. Call on the UI thread.
        public void ShowDevice(ILampDevice device, string name)
        {
            m_device = device ?? m_fallbackDevice;
            m_effect = null;
            m_mode = null;                              // make RenderFrame create the effect for this device

            if (m_device == null)
            {
                m_brushes = null;
                Content = new TextBlock { Text = m_fallbackError, TextWrapping = TextWrapping.Wrap };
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

            var caption = new TextBlock
            {
                Text = device != null ? name : $"{m_fallbackDevice.Name} (sample layout)",
                Foreground = new SolidColorBrush(Colors.LightGray),
                Opacity = 0.8,
                Margin = new Thickness(0, 0, 0, 6)
            };
            Grid.SetRow(caption, 0);

            var viewbox = new Viewbox { Child = canvas };
            Grid.SetRow(viewbox, 1);

            var grid = new Grid
            {
                Background = new SolidColorBrush(Colors.Black),
                Padding = new Thickness(10),
                RowDefinitions =
                {
                    new RowDefinition { Height = GridLength.Auto },
                    new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }
                }
            };
            grid.Children.Add(caption);
            grid.Children.Add(viewbox);
            Content = grid;
        }

        private void RenderFrame()
        {
            // A tick can already be queued when the timer stops
            if (m_stopped || m_device == null)
            {
                return;
            }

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
            for (int i = 0; i < m_brushes.Length && i < colors.Length; i++)
            {
                // Show alpha as brightness against black
                var color = colors[i];
                m_brushes[i].Color = ColorHelper.FromArgb(0xFF,
                    (byte)(color.R * color.A / 255), (byte)(color.G * color.A / 255), (byte)(color.B * color.A / 255));
            }
        }
    }
}
