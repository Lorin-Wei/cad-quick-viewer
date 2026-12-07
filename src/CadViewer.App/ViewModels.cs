using System.ComponentModel;
using System.IO;
using System.Windows.Media;
using CadViewer.Core.Markup;
using CadViewer.Core.Scene;

namespace CadViewer.App
{
    /// <summary>图层列表项</summary>
    public sealed class LayerItem : INotifyPropertyChanged
    {
        public SceneLayer Layer { get; }

        public LayerItem(SceneLayer layer)
        {
            Layer = layer;
            uint c = layer.Color;
            byte a = ColorCode.A(c);
            Brush = a < 2 ? Brushes.White : new SolidColorBrush(Color.FromRgb(ColorCode.R(c), ColorCode.G(c), ColorCode.B(c)));
        }

        public string Name => Layer.Name;
        public Brush Brush { get; }
        public string Info => $"{Layer.Name}\n图元数：{Layer.PrimitiveCount:N0}" + (Layer.Frozen ? "\n（冻结）" : Layer.InitiallyOn ? string.Empty : "\n（原图关闭）");

        public bool Visible
        {
            get => Layer.Visible;
            set
            {
                if (Layer.Visible == value) return;
                Layer.Visible = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Visible)));
            }
        }

        public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Visible)));

        public event PropertyChangedEventHandler PropertyChanged;
    }

    /// <summary>批注列表项</summary>
    public sealed class MarkupListItem
    {
        public MarkupItem Item { get; init; }
        public string Title { get; init; }
        public string Detail { get; init; }
    }

    public sealed class RecentItem
    {
        public string Path { get; init; }
        public string Name => System.IO.Path.GetFileName(Path);
        public string Folder => System.IO.Path.GetDirectoryName(Path);
    }
}
