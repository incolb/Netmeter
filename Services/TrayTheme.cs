using System.Drawing;
using System.Windows.Forms;

namespace TrafficMonitor.Services;

/// <summary>Tray / o'ng tugma menyusini (WinForms) tanlangan mavzuga (tungi: oq matn, kunduzgi: qora matn) moslaydi.</summary>
public static class TrayTheme
{
    public static void Apply(ContextMenuStrip menu, AppSettings s)
    {
        var t = StyleCatalog.Get(s.Style, s.Theme);
        string surfaceHex = StyleCatalog.Surface(t);
        Color bg = ColorTranslator.FromHtml(surfaceHex);
        Color fg = ColorTranslator.FromHtml(StyleCatalog.Solid(t.TextPrimary));
        Color hover = ColorTranslator.FromHtml(StyleCatalog.BlendOver(t.Hover, surfaceHex));
        Color border = ColorTranslator.FromHtml(StyleCatalog.BlendOver(t.CardBorder, surfaceHex));

        menu.Renderer = new ToolStripProfessionalRenderer(new ThemedColors(bg, hover, border)) { RoundedEdges = false };
        menu.BackColor = bg;
        menu.ForeColor = fg;
        foreach (ToolStripItem item in menu.Items)
        {
            item.BackColor = bg;
            item.ForeColor = fg;
        }
    }

    private sealed class ThemedColors : ProfessionalColorTable
    {
        private readonly Color _bg, _hover, _border;

        public ThemedColors(Color bg, Color hover, Color border)
        {
            _bg = bg;
            _hover = hover;
            _border = border;
            UseSystemColors = false;
        }

        public override Color ToolStripDropDownBackground => _bg;
        public override Color ImageMarginGradientBegin => _bg;
        public override Color ImageMarginGradientMiddle => _bg;
        public override Color ImageMarginGradientEnd => _bg;
        public override Color MenuItemSelected => _hover;
        public override Color MenuItemSelectedGradientBegin => _hover;
        public override Color MenuItemSelectedGradientEnd => _hover;
        public override Color MenuItemBorder => _border;
        public override Color MenuBorder => _border;
        public override Color SeparatorDark => _border;
        public override Color SeparatorLight => _border;
    }
}
