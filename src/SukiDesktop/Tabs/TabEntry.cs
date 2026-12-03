using System.Collections.Generic;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Hearthroom;

public abstract partial class TabEntry : INotifyPropertyChanged {
    public string Label { get; private set; } = "绮梦社";
    public Visibility Detail { get; private set; } = Visibility.Visible;
    public TabFolder Parent { get; internal set; }
    public Thickness Indent { get; private set; }
    public event PropertyChangedEventHandler PropertyChanged;
    internal void Rename(string label) {
        if (string.IsNullOrWhiteSpace(label) || label.Trim() == Label) return;
        Label = label.Trim();
        Changed(nameof(Label));
        if (this is BrowserTab) Changed(nameof(BrowserTab.Initial));
    }
    internal virtual void Compact(bool value) {
        Detail = value ? Visibility.Collapsed : Visibility.Visible;
        Changed(nameof(Detail));
    }
    internal void SetDepth(int depth, bool compact) {
        var left = compact ? System.Math.Min(depth * 3, 6) : System.Math.Min(depth * 12, 72);
        if (Indent.Left == left) return;
        Indent = new Thickness(left, 0, 0, 0);
        Changed(nameof(Indent));
    }
    protected void Changed(string property) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    internal bool Inside(TabFolder folder) {
        for (var parent = Parent; parent != null; parent = parent.Parent)
            if (parent == folder) return true;
        return false;
    }
}

public sealed partial class TabFolder : TabEntry {
    internal List<TabEntry> Children { get; } = new();
    public bool Expanded { get; private set; } = true;
    public string Glyph => Expanded ? "\uE838" : "\uE8B7";
    internal void Expand(bool expanded) {
        Expanded = expanded;
        Changed(nameof(Glyph));
    }
}

public sealed partial class TabRowSelector : DataTemplateSelector {
    public DataTemplate Tab { get; set; }
    public DataTemplate Folder { get; set; }
    protected override DataTemplate SelectTemplateCore(object item) => item is TabFolder ? Folder : Tab;
    protected override DataTemplate SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}
