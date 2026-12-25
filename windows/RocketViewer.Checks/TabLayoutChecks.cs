using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Xml.Linq;

internal static class TabLayoutChecks
{
    internal static void Run()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { CheckLayout(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) throw new Exception("Tab-Layout fehlerhaft", error);
    }

    private static void CheckLayout()
    {
        var assembly = typeof(TabLayoutChecks).Assembly;
        using var theme = assembly.GetManifestResourceStream("TabTheme.xaml")!;
        using var headers = assembly.GetManifestResourceStream("TabHeaders.xaml")!;
        var resources = (ResourceDictionary)XamlReader.Load(theme);
        var window = XDocument.Load(headers);
        var ns = window.Root!.Name.Namespace;
        foreach (var group in window.Descendants(ns + "TabControl"))
        {
            var tabs = new TabControl { FontSize = 14, UseLayoutRounding = true };
            foreach (var source in group.Elements(ns + "TabItem"))
            {
                var name = (string?)source.Attribute("Header") ??
                    string.Concat(source.Element(ns + "TabItem.Header")!.Descendants(ns + "TextBlock")
                        .Select(t => (string?)t.Attribute("Text")));
                var tab = new TabItem { Header = name, Style = (Style)resources[typeof(TabItem)] };
                if (source.Attribute("Margin") is {} margin)
                    tab.Margin = (Thickness)new ThicknessConverter().ConvertFromInvariantString(margin.Value)!;
                tabs.Items.Add(tab);
            }
            foreach (int width in new[] { 650, 1080, 1600 })
            for (int i = 0; i < tabs.Items.Count; i++)
            {
                tabs.SelectedIndex = i;
                var size = new Size(width,400);
                tabs.Measure(size);
                tabs.Arrange(new Rect(size));
                var tab = (TabItem)tabs.Items[i];
                var surface = (Border)tab.Template.FindName("Surface",tab);
                var bounds = surface.TransformToAncestor(tabs).TransformBounds(new Rect(surface.RenderSize));
                if (tab.Margin != new Thickness(0) || bounds.Width <= 0 || bounds.Right > width ||
                    bounds.Top < 0 || bounds.Left < 0 || VisualTreeHelper.GetClip(tab) != null)
                    throw new Exception($"Tab {tab.Header} bei Breite {width} wird beschnitten.");
            }
        }
    }
}
