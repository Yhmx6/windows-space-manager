using System.Windows.Input;
using System;
using System.Windows;
using System.Windows.Media;
using static SpaceManager.MapPaint;

namespace SpaceManager
{
    internal static class Desk
    {
        internal static bool Dark;
        internal static double UsedRatio(Volume d)=>d!=null&&d.Online&&d.Total>0?Math.Max(0,Math.Min(1,d.Used/(double)d.Total)):0;
        internal static SolidColorBrush Paper=>Brush(Dark?"#000000":"#FFFFFF");
        internal static SolidColorBrush Ink=>Brush(Dark?"#F4F5F8":"#15191F");
        internal static SolidColorBrush Dim=>Brush(Dark?"#B5B9C2":"#555B65");
        internal static SolidColorBrush Line=>Brush(Dark?"#34363C":"#DADBDE");
        internal static SolidColorBrush Subtle=>Brush(Dark?"#191A1E":"#F2F3F5");
        internal static SolidColorBrush Focus=>Brush(Dark?"#9BB2FF":"#3955AD");
        internal const string Drive="M2,13 L6,5 H18 L22,13 V18 Q22,20 20,20 H4 Q2,20 2,18 Z M2,13 H22 M16,16.5 H18";
        internal const string Bin="M3,6 H21 M9,6 V3 H15 V6 M6,7 L7,21 H17 L18,7 M10,10 V18 M14,10 V18";
        internal static string Label(Volume d)=> string.IsNullOrWhiteSpace(d.Label)?d.Removable?"移动磁盘":"本地磁盘":d.Label;
        internal static string Amount(long? b)
        {
            if(!b.HasValue)return "待核实";
            double x=Math.Max(0,b.Value);
            var units=new[]{"B","KiB","MiB","GiB","TiB","PiB","EiB"};
            int i=0;while(x>=1024 && i<6){x/=1024;i++;}
            return x.ToString(i>=4?"0.##":"0.#",Info.Display)+" "+units[i];
        }
        internal static string Percent(long? part,long? total)
        {
            if(!part.HasValue || !total.HasValue || total<=0)return "";
            double pct=100d*part.Value/total.Value;
            return pct>0 && pct<.05?"<0.1%":pct.ToString("0.#",Info.Display)+"%";
        }
        internal static string Fit(string text,double width,double size,Typeface type,double ppd)
        {
            return new FormattedText(text??"",Info.Display,FlowDirection.LeftToRight,type,size,Ink,ppd).WidthIncludingTrailingWhitespace<=width?text:null;
        }
    }

    internal sealed partial class SpaceTile
    {
        internal bool Overview;
        internal bool Inspectable { get; set; }
        internal bool DragSource;
        internal bool Tail=>Node.Key=="tail";
        internal string CardValue=>Node.Bytes==null?"待核实":(Node.Partial&&!Overview?"≥ ":"")+Desk.Amount(Node.Bytes);
        internal static string CategoryIcon(string s)=>s switch {
            Kind.Project=>"M2,6 Q2,4 4,4 H9 L12,7 H20 Q22,7 22,9 V18 Q22,20 20,20 H4 Q2,20 2,18 Z M7,12 H17 M7,16 H13",
            Kind.Pending=>IconFor(AppPurpose.Other),
            Kind.Archive=>IconFor("压缩包"),
            Kind.Downloads=>"M12,3 V15 M7,10 L12,15 L17,10 M3,15 V20 H21 V15",
            Kind.Shared=>"M9,15 L15,9 M10,7 L13,4 A5,5 0 0 1 20,11 L17,14 M7,10 L4,13 A5,5 0 0 0 11,20 L14,17",
            Kind.Residual=>"M11,3 A8,8 0 1 0 11.01,3 M17,17 L22,22 M11,7 V11 M11,14 V14.3",
            DiskBreakdown.Games=>IconFor(AppPurpose.Games),
            DiskBreakdown.Apps=>"M3,4 Q3,3 4,3 H9 Q10,3 10,4 V9 Q10,10 9,10 H4 Q3,10 3,9 Z M14,4 Q14,3 15,3 H20 Q21,3 21,4 V9 Q21,10 20,10 H15 Q14,10 14,9 Z M3,15 Q3,14 4,14 H9 Q10,14 10,15 V20 Q10,21 9,21 H4 Q3,21 3,20 Z M14,15 Q14,14 15,14 H20 Q21,14 21,15 V20 Q21,21 20,21 H15 Q14,21 14,20 Z",
            DiskBreakdown.SystemFiles=>"M9,3 L10,1 H14 L15,4 L17,5 L20,4 L22,8 L20,10 V14 L22,16 L20,20 L17,19 L15,20 L14,23 H10 L9,20 L7,19 L4,20 L2,16 L4,14 V10 L2,8 L4,4 L7,5 Z M8,12 A4,4 0 1 1 16,12 A4,4 0 1 1 8,12",
            DiskBreakdown.Media=>IconFor(AppPurpose.Media),
            DiskBreakdown.Documents=>IconFor(AppPurpose.Office),
            _=>IconFor(null)
        };
        internal static SolidColorBrush CategoryPaint(string name)=> Brush(name switch{
            DiskBreakdown.Games=>"#7977D6",DiskBreakdown.Apps=>"#32999E", DiskBreakdown.SystemFiles=>"#758096",
            Kind.Project=>"#4269CA",Kind.Archive=>"#52895C",Kind.Downloads=>"#2587AE",Kind.Shared=>"#9964AD",
            Kind.Pending=>"#BD8051",Kind.Residual=>"#738297",DiskBreakdown.Media=>"#DE9133", DiskBreakdown.Documents=>"#9167C8",_=>"#647C99"
        });
        private static string Subject(StoragePart p)
        {
            if(p.Kind==Kind.Game)return "游戏";
            if(p.Kind==Kind.App)return "应用";
            string title=p.Reason.Split('·')[0].Trim();
            return title.Length<=8 && (title.Contains("工程")||title.Contains("工作流")||title.Contains("剪辑"))?title:"项目";
        }
        private static string SubjectIcon(string name)=>name switch
        {
            "开发工程" or "网页工程"=>IconFor(AppPurpose.Dev),
            "剪辑工程" or "剪辑归档"=>IconFor(AppPurpose.Media),
            "设计工程"=>IconFor(AppPurpose.Design),
            "建模工程"=>"M12,2 L21,7 L12,12 L3,7 Z M3,7 V17 L12,22 L21,17 V7 M12,12 V22",
            "游戏"=>IconFor(AppPurpose.Games),
            "应用"=>CategoryIcon(Kind.App),
            "AI 工作流"=>IconFor(AppPurpose.Support),
            _=>CategoryIcon(Kind.Project)
        };
        private Frost frost;
        private Point reflection=new Point(.31,.16);
        internal Color GlowColor=>Overview ? CategoryPaint(Node.Name).Color : frost!=null ? Frost.Paint(frost.Hue,frost.Sat,.54) : (panelTint??Desk.Line).Color;
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if(Line||ActualWidth<35||ActualHeight<35)return;
            var p=e.GetPosition(this);
            var at=new Point(p.X/ActualWidth,p.Y/ActualHeight);
            if((at-reflection).Length>.025){reflection=at;InvalidateVisual();}
        }
        private void DrawStorage(DrawingContext dc,double width,double height,double ppd,bool active)
        {
            double w=Spot.Square.Width,h=Spot.Square.Height;
            if(w<2 || h<2)return;
            double a=Math.Min(w,h),radius=Math.Min(13,Math.Max(4,a*.105));
            var r=new Rect((width-w)/2,(height-h)/2,w,h);
            bool hot=IsKeyboardFocused||IsMouseOver;
            if(Lifted)
            {
                var stroke=new Pen(Desk.Dim,1.3){DashStyle=new DashStyle(new[]{3d,3d},0)};
                dc.DrawRoundedRectangle(Desk.Subtle,stroke,r,radius,radius);
                Write(dc,CardValue,r.X,r.Y+h*.5,w,13,Desk.Dim,ppd,Strong,TextAlignment.Center);
                return;
            }
            bool location=Node.Leaf?.Source is StoragePart || (!Node.IsGroup && Node.Leaf?.App==null);
            bool objectTile=location && !Overview && Node.Category is Kind.Game or Kind.Project or Kind.App;
            bool plain=Overview || Tail || location && !objectTile;
            if(panelTint==null || sampled!=logo){panelTint=PanelColor();sampled=logo;frost=null;}
            var tint=Overview?CategoryPaint(Node.Name):location?CategoryPaint(Node.Category):panelTint;
            SolidColorBrush primary=plain?Desk.Ink:Brushes.White;
            SolidColorBrush secondary=plain?Desk.Dim:Brush("#F0F3FA");
            SolidColorBrush iconTint=Mix(tint,Desk.Dark?.73:.92,Desk.Dark?"#FFFFFF":"#162437");
            if(objectTile)iconTint=Brushes.White;
            var shadow=r;shadow.Offset(0,1.5);
            dc.DrawRoundedRectangle(Brush(Desk.Dark?"#48000000":"#241B2856"),null,shadow,radius,radius);
            if(logo!=null && visualEntry!=null && !Overview && !Tail)
            {
                PaintCover(dc,r,radius,active,ppd);return;
            }
            if(plain)
            {
                var face=Desk.Dark?Brush("#A71B1D25"):Brush("#99FFFFFF");
                dc.DrawRoundedRectangle(face,null,r,radius,radius);
                var c=tint.Color;
                var veil=new LinearGradientBrush(Color.FromArgb(Desk.Dark?(byte)44:(byte)29,c.R,c.G,c.B),
                    Color.FromArgb(Desk.Dark?(byte)23:(byte)8,c.R,c.G,c.B),45);
                dc.DrawRoundedRectangle(veil,null,r,radius,radius);
                Frost.Rim(dc,r,radius,hot,Color.FromArgb(Desk.Dark?(byte)202:(byte)72,c.R,c.G,c.B));
            }
            else
            {
                frost??=new Frost(logo,panelTint.Color);
                frost.Draw(dc,r,radius,hot,reflection,IsPressed);
            }
            if(active)
            {
                dc.DrawRoundedRectangle(Brush(Desk.Dark?"#14FFFFFF":"#13003870"),Outline(hot||Matched?Desk.Focus:Brush("#178366"),2),r,radius,radius);
                var sub=r;sub.Inflate(-2,-2);
                dc.DrawRoundedRectangle(null,Outline(Brush("#CBFFFFFF"),1),sub,radius-2,radius-2);
            }
            double pad=Math.Min(15,Math.Max(4,w*.043)),tw=w-pad*2;
            double fs=Math.Min(17.7,Math.Max(11.2,Math.Min(w*.124,h*.159)));
            double amountFont=Math.Max(10,Math.Min(15.5,fs*.90));
            double logoSize=Tail?0:Math.Min(57,Math.Min(w*.43,h*.406));
            string percent=Desk.Percent(Node.Bytes,Basis);
            string val=CardValue;
            if(Overview && w>=135 && h>=92 && percent!="" && Desk.Fit(val+"  ·  占已用 "+percent,tw,amountFont,Body,ppd)!=null)
                val+="  ·  占已用 "+percent;
            if(!plain && w>=118 && h>=91 && percent!="" && Desk.Fit(val+"  |  "+percent,tw,amountFont,Body,ppd)!=null)val+="  |  "+percent;
            while(amountFont>9.6 && Desk.Fit(val,tw,amountFont,Body,ppd)==null)amountFont-=.5;
            if(Inspectable && h>150 && w>118) val+="   ›";
            string name=Overview ? Kind.Display(Node.Name) : Node.Name;
            if(Node.Leaf?.File is FileRow file)
            {
                val=file.Link?"链接或占位":file.Folder&&!file.Measured?"待核算":CardValue;
                if(file.Protected)name="受保护  "+name;
            }
            string subject=Overview&&Node.Name==Kind.System?"只读":objectTile && Node.Leaf?.Source is StoragePart source?Subject(source):
                visualEntry!=null && !string.IsNullOrEmpty(visualEntry.Type)?visualEntry.Type+" 文件":"";
            bool tag=subject!="" && h>164 && w>111;
            bool balance=Overview&&Node.Name==Kind.Residual;
            if(balance || Overview && Node.Name==Kind.System)
                while(fs>10.4 && Desk.Fit(name,tw,fs,Strong,ppd)==null)fs-=.35;
            bool stacked=tw>67 && h>135 && Desk.Fit(name,tw,fs,Strong,ppd)==null;
            string[] lines={name};
            if(balance && h>=75 && Desk.Fit(name,tw,fs,Strong,ppd)==null)lines=new[]{"文件统计","以外的占用"};
            else if(stacked)
            {
                int split=0;
                var breaks=System.Globalization.StringInfo.ParseCombiningCharacters(name);
                foreach(var point in breaks)
                {
                    if(point==0 || Desk.Fit(name.Substring(0,point),tw,fs,Strong,ppd)==null)continue;
                    split=point;
                }
                if(split>1)
                {
                    int space=name.LastIndexOf(' ',split);
                    if(space>split*.55)split=space;
                    lines=new[]{name.Substring(0,split).Trim(),name.Substring(split).Trim()};
                }
            }
            bool hasName=Tail || (w>=53 && h>=52);
            bool hasValue=Tail || (h>=72 && w>=49) || (w>=83 && h>=44) || (h>=59 && w>=70);
            bool showIcon=!Tail;
            if (h<76 && w>=105 && !Tail)
            {
                var icon=Math.Min(32,h*.58);
                if(Overview || location && logo==null) Icon(dc,CategoryIcon(Overview?Node.Name:Node.Category),r.Left+icon*.5+8,r.Top+h*.5,icon,iconTint);
                else DrawMark(dc,r.Left+icon*.5+8,r.Top+h*.5,icon,primary,ppd);
                double left=r.Left+icon+15;
                Write(dc,name,left,r.Top+h*.5-(h>37?8:0),w-icon-19,11.7,primary,ppd,Strong);
                if(h>37)Write(dc,CardValue,left,r.Top+h*.5+8,w-icon-19,10.8,secondary,ppd);
                return;
            }
            if(!hasName && !hasValue)logoSize=Math.Min(37,a*.68);
            if(Tail && h<48) {hasValue=false;fs=11;}
            double nameH=hasName?lines.Length*fs*1.29:0;
            double valueH=hasValue?amountFont*1.35:0;
            double between=showIcon && (hasValue||hasName)?Math.Min(10,h*.052):0;
            if (showIcon && (hasName||hasValue))
                logoSize=Math.Min(logoSize, Math.Max(12,h-nameH-valueH-between-9));
            double y=r.Top+(h-logoSize-between-nameH-valueH-(tag?23:0))/2;
            if(showIcon)
            {
                if(Overview || location && logo==null)
                    Icon(dc,objectTile?SubjectIcon(subject):CategoryIcon(Overview?Node.Name:Node.Category),r.Left+w/2,y+logoSize*.5,logoSize,iconTint,1.85);
                else DrawMark(dc,r.Left+w/2,y+logoSize*.5,logoSize,primary,ppd);
                y+=logoSize+between;
            }
            if(hasName)
            {
                foreach(string label in lines)
                {
                    Write(dc,label,r.Left+pad,y+fs*.64,tw,fs,primary,ppd,Strong,TextAlignment.Center);
                    y+=fs*1.29;
                }
            }
            if(tag)Write(dc,subject,r.Left+pad,y+valueH+16,tw,12,secondary,ppd,Body,TextAlignment.Center);
            if(Inspectable && h>175 && w>135)
                Write(dc,"点此细分",r.Left+pad,r.Bottom-23,tw,12,Desk.Focus,ppd,Body,TextAlignment.Center);
            if(hasValue)
                Write(dc,val,r.Left+pad,y+amountFont*.68,tw,amountFont,secondary,ppd,Body,TextAlignment.Center);
        }
    }
}

