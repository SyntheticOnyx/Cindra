using System.Windows;
using System.Windows.Media;

namespace Cindra
{
    public partial class MainWindow
    {
        private const string PlayGlyph = "\uE768";
        private const string PauseGlyph = "\uE769";
        private const string StopGlyph = "\uE71A";
        private const string SoundGlyph = "\uE767";
        private const string MutedGlyph = "\uE74F";

        private static Brush Paint(string key) => (Brush)Application.Current.FindResource(key);

        private static FontFamily IconFont => (FontFamily)Application.Current.FindResource("Font.Icon");
    }
}
