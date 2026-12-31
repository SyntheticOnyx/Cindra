using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using static Cindra.Core.Localizer;

namespace Cindra
{
    public partial class MainWindow
    {
        private static readonly Regex TermsLink = new(@"\[([^\]]+)\]\((https://[^)\s]+)\)");

        private void BtnSafetyTerms_Click(object sender, RoutedEventArgs e)
        {
            BuildTerms();
            TermsOverlay.Visibility = Visibility.Visible;
        }

        private void BtnTermsBack_Click(object sender, RoutedEventArgs e) => TermsOverlay.Visibility = Visibility.Collapsed;

        private void BuildTerms()
        {
            PanelTerms.Children.Clear();
            foreach (var line in T("terms.body").Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.StartsWith("## "))
                {
                    var heading = TermsBlock(line[3..], "Brush.Text", 14);
                    heading.FontWeight = FontWeights.Bold;
                    heading.Margin = new Thickness(0, PanelTerms.Children.Count > 0 ? 18 : 0, 0, 6);
                    PanelTerms.Children.Add(heading);
                }
                else if (line.StartsWith("- "))
                {
                    var bullet = new DockPanel { Margin = new Thickness(2, 0, 0, 4) };
                    var dot = new TextBlock { Text = "•", Foreground = (Brush)FindResource("Brush.AccentText"), FontSize = 13, LineHeight = 20, Margin = new Thickness(0, 0, 10, 0) };
                    DockPanel.SetDock(dot, Dock.Left);
                    bullet.Children.Add(dot);
                    bullet.Children.Add(TermsBlock(line[2..], "Brush.TextSecondary", 13));
                    PanelTerms.Children.Add(bullet);
                }
                else
                {
                    var paragraph = TermsBlock(line, "Brush.TextSecondary", 13);
                    paragraph.Margin = new Thickness(0, 0, 0, 8);
                    PanelTerms.Children.Add(paragraph);
                }
            }
            ScrollTerms.ScrollToTop();
        }

        private TextBlock TermsBlock(string text, string brush, double size)
        {
            var block = new TextBlock { Foreground = (Brush)FindResource(brush), FontSize = size, LineHeight = 20, TextWrapping = TextWrapping.Wrap };
            int done = 0;
            foreach (Match match in TermsLink.Matches(text))
            {
                block.Inlines.Add(new Run(text[done..match.Index]));
                string address = match.Groups[2].Value;
                var link = new Hyperlink(new Run(match.Groups[1].Value)) { Foreground = (Brush)FindResource("Brush.AccentText"), ToolTip = address };
                link.Click += (_, _) => OpenLink(address);
                block.Inlines.Add(link);
                done = match.Index + match.Length;
            }
            block.Inlines.Add(new Run(text[done..]));
            return block;
        }
    }
}
