using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Cindra
{
    public partial class MainWindow
    {
        private bool _drawingInputEmojis;

        private void StartEmojiInput()
        {
            TxtMessage.TextChanged += (_, _) => DrawInputEmojis();
            TxtMessage.SelectionChanged += (_, _) => DrawInputEmojis();
            TxtMessage.SizeChanged += (_, _) => DrawInputEmojis();
            TxtMessage.IsKeyboardFocusedChanged += (_, _) => DrawInputEmojis();
            TxtMessage.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => DrawInputEmojis()));
        }

        private void DrawInputEmojis()
        {
            if (_drawingInputEmojis) return;
            _drawingInputEmojis = true;
            try
            {
                EmojiLayer.Children.Clear();
                var found = FindColorEmojis(TxtMessage.Text).ToList();
                if (found.Count == 0) return;

                TxtMessage.UpdateLayout();
                double top = TxtMessage.Padding.Top;
                EmojiLayer.Clip = new RectangleGeometry(new Rect(0, top, TxtMessage.ActualWidth,
                    Math.Max(0, TxtMessage.ActualHeight - top - TxtMessage.Padding.Bottom)));

                int selectionStart = TxtMessage.SelectionStart;
                int selectionEnd = selectionStart + TxtMessage.SelectionLength;
                var background = Paint("Brush.Field");

                foreach (var (index, length, image) in found)
                {
                    Rect from = TxtMessage.GetRectFromCharacterIndex(index);
                    Rect to = TxtMessage.GetRectFromCharacterIndex(index + length - 1, true);
                    if (from.IsEmpty || to.IsEmpty || Math.Abs(from.Top - to.Top) > 1) continue;

                    double width = to.X - from.X - 2;
                    if (width <= 0 || from.Bottom <= top || from.Top >= TxtMessage.ActualHeight) continue;

                    var cell = new Grid { Width = width, Height = from.Height, Background = background };
                    if (TxtMessage.IsKeyboardFocused && index >= selectionStart && index + length <= selectionEnd)
                        cell.Children.Add(new Rectangle { Fill = TxtMessage.SelectionBrush, Opacity = TxtMessage.SelectionOpacity });

                    double size = Math.Min(width, from.Height);
                    cell.Children.Add(new Image { Source = image, Width = size, Height = size });

                    Canvas.SetLeft(cell, from.X + 1);
                    Canvas.SetTop(cell, from.Top);
                    EmojiLayer.Children.Add(cell);
                }
            }
            finally
            {
                _drawingInputEmojis = false;
            }
        }
    }
}
