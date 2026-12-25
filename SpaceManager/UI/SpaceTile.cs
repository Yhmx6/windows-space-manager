using System;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Input;
using static SpaceManager.MapPaint;

namespace SpaceManager
{
    internal sealed partial class SpaceTile : MapButton
    {
        public SpaceNode Node { get; private set; }
        internal string BaseHint { get; private set; }
        private int iconTicket;
        public TileSpot Spot { get; private set; }
        public bool Linked, Muted, Matched, Selected;
        private ImageSource logo;
        internal Action ArtChanged;
        private readonly Brush accent;
        private bool unknown;
        public SpaceTile(SpaceNode node, Brush drive, bool filtered, bool gray)
        {
            Node = node;
            accent = drive;
            unknown = gray || !node.Bytes.HasValue;
            Muted = filtered && node.Matches == 0;
            Matched = filtered && !Muted;
            Draw = DrawTile;
            BindContent(node);
            SizeChanged+=(s,e)=>{if(visualEntry!=null)RequestContent(visualEntry);};
        }
        internal void UpdateNode(SpaceNode node, long basis)
        {
            var previous = Node;
            bool redraw = previous.Bytes != node.Bytes || previous.Name != node.Name || previous.Partial != node.Partial ||
                previous.Items.Length != node.Items.Length || Basis != basis;
            Node = node;
            Basis = basis;
            unknown = !node.Bytes.HasValue;
            if (redraw || !node.IsGroup)
            {
                BindContent(node);
                if (redraw) InvalidateVisual();
            }
        }
        private void BindContent(SpaceNode node)
        {
            bool filtered = Matched || Muted;
            var full = node.Name + (node.IsGroup ? "  ·  " + node.Items.Length + " 项" : "") + "  ·  " + (node.Leaf?.File?.Size ?? node.Amount);
            string summary;
            if (node.IsGroup)
            {
                string sample = string.Join("\n", node.Items.Take(4).Select(i => i.Name + "   " + (i.Partial && i.Bytes.HasValue ? "≥ " : "") + Info.Bytes(i.Bytes, 2)));
                summary = full + (filtered ? $"，匹配 {node.Matches} 项" : "") + "\n" + sample
                    + (node.Items.Length > 4 ? "\n还有 " + (node.Items.Length - 4) + " 项" : "") + "\n点击展开此组";
            }
            else if(node.Leaf.Source is VolumeReserve)
                summary=full+"\nWindows 已核实的预留空间，仅查看，无文件路径。";
            else if (node.Leaf.App is AppRow row)
            {
                var purpose = row.Purpose;
                summary = row.Hint + "\n" + (string.IsNullOrEmpty(purpose.Subtitle) ? "" : purpose.Subtitle + "  ·  ") + purpose.Reason
                    + "\n" + (row.Bytes.HasValue ? Info.Bytes(row.Bytes, 2) + "  ·  " : "") + row.SizeHint;
                RequestIcon(row.RequestImage());
            }
            else if(node.Leaf.Source is StoragePart part)
            {
                summary=full+"\n"+part.Reason+"\n"+part.Path;
                if(part.Kind is Kind.Game or Kind.App)
                    RequestIcon(node.Leaf.ArtworkCatalog is Snapshot catalog
                        ? Icons.ForOwner(part.Owner,catalog) : Icons.ForPart(part));
                else
                {
                    var entry=part.Poster??part.Entry;
                    if(entry!=null)summary+="\n"+(part.Poster!=null?"工程封面 · "+entry.Name:entry.Type+" 文件");
                    RequestContent(entry);
                }
            }
            else
                summary = node.Leaf.File?.Tip + "\n" + node.Leaf.File?.Size;
            BaseHint = summary;
            Describe(full, summary);
        }
        internal bool HasArtwork=>logo!=null;
        internal void RefreshOwner(Snapshot snapshot,System.Collections.Generic.HashSet<string> owners)
        {
            var leaf=Node.Leaf;
            string id=leaf?.App?.OwnerId??(leaf?.Source as StoragePart)?.Owner;
            if(leaf?.Category is not (Kind.App or Kind.Game) || string.IsNullOrEmpty(id) ||
                owners!=null && !owners.Contains(id))return;
            RequestIcon(Icons.ForOwner(id,snapshot));
        }
        internal void RefreshProductImage(Snapshot latest, System.Collections.Generic.IEnumerable<string> drives)
        {
            if(Node.Leaf?.ArtworkCatalog is not Snapshot previous || ReferenceEquals(previous,latest))return;
            string id=Node.Leaf.Id;
            bool HasProduct(Snapshot snapshot,string drive)=>snapshot.Drive(drive)?.Breakdown
                .Any(p=>p.Owner==id && Icons.IsCatalogProduct(p))==true;
            Node.Leaf.ArtworkCatalog=latest;
            if(drives.Any(d=>HasProduct(previous,d) || HasProduct(latest,d)))
                RequestIcon(Icons.ForOwner(id,latest));
        }
        private async void RequestIcon(System.Threading.Tasks.Task<ImageSource> request)
        {
            int mine = ++iconTicket;
            var image = await request;
            if (mine != iconTicket || ReferenceEquals(image, logo)) return;
            logo = image;
            InvalidateVisual();
            if (IsLoaded) ArtChanged?.Invoke();
        }
        public void Place(TileSpot spot)
        {
            Spot = spot;
            InvalidateVisual();
        }
        public void Link(bool on)
        {
            if (Linked == on)
                return;
            Linked = on;
            InvalidateVisual();
        }
        public bool Line;
        private string FileLabel => Node.Leaf?.File is FileRow item ?
            item.Link ? "链接或占位" : !item.Measured && item.Folder ? "待核算" : item.Size : Node.Amount;
        private void DrawMark(DrawingContext dc,double x,double y,double size,Brush ink,double ppd)
        {
            var file = Node.Leaf?.File;
            if (Node.IsGroup)
            {
                string icon = Node.Key.StartsWith("size:",StringComparison.Ordinal) || Node.Key.StartsWith("range:",StringComparison.Ordinal) ? null : Node.Category;
                Icon(dc, IconFor(icon),x,y,size,ink,1.85);
            }
            else if (logo != null)
            {
                double s = Math.Min(size,64);
                double ratio=logo.Height>0?logo.Width/logo.Height:1;
                double dw=ratio>1?s:s*ratio,dh=ratio>1?s/ratio:s;
                var bounds=new Rect(x-dw*.5,y-dh*.5,dw,dh);
                dc.PushClip(new RectangleGeometry(bounds,s*.18,s*.18));
                dc.DrawImage(logo,bounds);
                dc.Pop();
            }
            else if (file != null)
                Icon(dc,IconFor(file.Folder ? "文件夹" : Node.Category),x,y,size,ink,1.8);
            else
            {
                string mark = Node.Leaf?.Mark ?? "?";
                if (size < 19 && mark.Length>1)
                    mark = System.Globalization.StringInfo.GetNextTextElement(mark);
                Write(dc,mark,x-size*.8,y-.4,size*1.6,size * (mark.Length>1 ? .78 : .87),ink,ppd,Strong,TextAlignment.Center);
            }
        }
        private void DrawLineItem(DrawingContext dc,double w,double h,double px,bool hot, SolidColorBrush tint)
        {
            if (w < 50 || h<14) return;
            if (hot)
                dc.DrawRoundedRectangle(Desk.Dark?Brush("#23384A"):Mix(tint,.12), IsKeyboardFocused || Selected ? Outline(tint) : null,new Rect(1,1,w-2,h-2),6,6);
            var file = Node.Leaf.File;
            double iconSide = Math.Min(32,h-10);
            if (iconSide>0)
            {
                dc.DrawRoundedRectangle(Mix(tint,.12),null,new Rect(6,(h-iconSide)/2,iconSide,iconSide),6,6);
                DrawMark(dc,6+iconSide/2,h/2,iconSide*.74,tint,px);
            }
            bool wide = w>530;
            double amount = w>=300 ? 99 : 83;
            double rightEdge = wide ? w*.49-8 : w-amount;
            bool sub = h>=43 && file==null && !wide;
            double left = iconSide+14;
            Write(dc,Node.Name,left,sub?h/2-8:h/2,rightEdge-left, w>=300?13.4:12.5,Desk.Ink,px,Strong);
            if (sub)
            {
                var app = Node.Leaf.App;
                string hint = app?.TagText.Length>0 ? app.TagText : app?.Purpose.Subtitle;
                if (string.IsNullOrWhiteSpace(hint)) hint = app?.App.Kind;
                Write(dc,hint,left,h/2+10,rightEdge-left,11.6,Desk.Dim,px);
            }
            if (wide)
            {
                var purpose = Node.Leaf.App?.Purpose;
                Write(dc,file?.Chip ?? (purpose?.Name),w*.49,h/2,w*.16,12.5,Desk.Dim,px);
                Write(dc,file?.Day ?? Node.Leaf.App?.App.Kind,w*.667,h/2,w*.16,12.3,Desk.Dim,px);
            }
            Write(dc,FileLabel,w-amount,h/2,amount-8,w>=300?13:11.7,Desk.Ink,px,Strong,TextAlignment.Right);
            dc.DrawLine(Outline(Desk.Line,.8),new Point(5,h-.5),new Point(w-4,h-.5));
        }
        private void DrawTile(DrawingContext dc, double width, double height, double ppd)
        {
            bool hover = IsKeyboardFocused || IsMouseOver;
            bool active = hover || Linked || Selected || Matched;
            var value = Node.Leaf;
            SolidColorBrush baseColor = unknown ? Brush("#78888E") :
                Node.Category == null || Node.Key.StartsWith("size:",StringComparison.Ordinal) ? (SolidColorBrush)accent : Tone(Node.Category);
            if (Muted && !hover && !Linked) dc.PushOpacity(.30);
            if (Line)
            {
                DrawLineItem(dc,width,height,ppd,active,baseColor);
                if (Muted && !hover && !Linked) dc.Pop();
                return;
            }
            DrawStorage(dc,width,height,ppd,active);
            if (Muted && !hover && !Linked) dc.Pop();
        }
    }
}

